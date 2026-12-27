(() => {
    'use strict';
    const byId = id => document.getElementById(id);
    const form = byId('dr-form');
    if (!form) return;

    const fields = form.elements;
    const reopen = Boolean(fields.Reopen);
    const review = byId('dr-confirm');
    const submit = review.querySelector('[type=submit]');
    const preview = byId('dr-preview');
    const separate = byId('dr-separate');
    const common = byId('dr-common');
    const split = byId('dr-split');
    const radios = common ? Array.from(common.querySelectorAll('input')) : [];
    const items = split ? Array.from(split.querySelectorAll('select')) : [];
    const root = form.closest('.deposit-review');
    const invalid = byId('dr-invalid');
    const write = (key, value) => root.querySelectorAll('[data-' + key + ']').forEach(node => node.textContent = value);
    const show = (key, visible) => root.querySelectorAll('[data-' + key + ']').forEach(node => node.hidden = !visible);
    const euro = new Intl.NumberFormat('bg-BG', { useGrouping: 'always' });
    function money(cents) {
        const abs = cents < 0n ? -cents : cents;
        return (cents < 0n ? '−' : '') + euro.format(abs / 100n) + ',' + String(abs % 100n).padStart(2, '0') + ' €';
    }

    // Only the split between an earlier error and a current refund varies here.
    // The server already evaluated handovers, deductions and other sources.
    function calculation() {
        const basis = radios.find(input => input.checked)?.value;
        const choices = [], errors = [], refunds = [];
        let old = 0n, returned = 0n;
        for (const select of items) {
            const kind = separate?.checked ? select.value : basis;
            if (kind !== 'error' && kind !== 'refund') return null;
            const { payment, cents } = select.dataset;
            choices.push({ paymentN: payment, kind });
            if (kind === 'error') {
                errors.push('№' + payment);
                old += BigInt(cents);
            } else {
                refunds.push('№' + payment);
                returned += BigInt(cents);
            }
        }
        if (!choices.length) return null;
        const order = BigInt(form.dataset.orderCents) - returned;
        return { choices: JSON.stringify(choices), errors, refunds, old, returned,
            order, total: BigInt(form.dataset.otherCents) + order };
    }

    function clearError() {
        invalid.hidden = true;
        form.querySelectorAll('[aria-invalid]').forEach(node => {
            node.removeAttribute('aria-invalid');
            node.removeAttribute('aria-errormessage');
        });
    }

    function update() {
        const single = !separate?.checked;
        common.hidden = common.disabled = !single;
        split.hidden = single;
        items.forEach(item => item.disabled = single);
        const result = calculation();
        // Never carry over evidence referencing a different set of corrections.
        if (fields.Choices.value !== (result?.choices ?? '')) {
            for (const input of [fields.Note, fields.Settlement, fields.RefundAmount, fields.RefundDate]) input.value = '';
        }
        fields.Choices.value = result?.choices ?? '';
        clearError();
        preview.disabled = !result;
        byId('dr-evidence').hidden = byId('dr-math').hidden = !result;
        byId('dr-effect').classList.toggle('dr-ready', Boolean(result));
        const old = byId('dr-error'), refund = byId('dr-refund');
        old.disabled = old.hidden = !result?.old;
        refund.disabled = refund.hidden = !result?.returned;
        show('old-result', Boolean(result?.old));
        show('return-result', Boolean(result?.returned));
        write('total', result ? money(result.total) : '—');
        if (!result) return;
        write('order', money(result.order));
        write('refund', money(-result.returned));
        write('old-label', result.errors.join(', ') + ' · ' + money(result.old));
        write('refund-label', result.refunds.join(', ') + ' · ' + money(result.returned));
    }

    function fail(field, text) {
        invalid.textContent = text;
        invalid.hidden = false;
        field.setAttribute('aria-invalid', 'true');
        field.setAttribute('aria-errormessage', invalid.id);
        field.focus();
        return null;
    }

    function evidence() {
        if (reopen) return 'reopen';
        const result = calculation();
        if (!result || result.choices !== fields.Choices.value) return null;
        const { Settlement, Note, RefundAmount, RefundDate } = fields;
        if (result.old && !Settlement.value.trim()) {
            return fail(Settlement, 'Опишете как е уредена разликата за стария период със счетоводството.');
        }
        if (result.returned) {
            const match = /^(\d+)(?:[.,](\d{1,2}))?$/.exec(RefundAmount.value.trim());
            if (!match || BigInt(match[1] + (match[2] ?? '').padEnd(2, '0')) !== result.returned) {
                return fail(RefundAmount, 'Потвърдете точната сума по избраните записи · ' + money(result.returned) + '.');
            }
            if (!RefundDate.value || !RefundDate.validity.valid ||
                RefundDate.value < RefundDate.min || RefundDate.value > RefundDate.max) {
                return fail(RefundDate, 'Посочете дата на връщане в указания период.');
            }
        }
        if (!Note.value.trim()) return fail(Note, 'Добавете обосновка на решението.');
        return JSON.stringify([result.choices, Settlement.value, Note.value, RefundAmount.value, RefundDate.value]);
    }

    if (!reopen) {
        separate?.addEventListener('change', () => {
            if (separate.checked) {
                const basis = radios.find(input => input.checked)?.value ?? '';
                items.forEach(select => select.value = basis);
            } else {
                radios.forEach(input => input.checked = items.every(select => select.value === input.value));
            }
            update();
        });
        common.addEventListener('change', update);
        split.addEventListener('change', update);
        byId('dr-evidence').addEventListener('input', clearError);
        root.querySelector('[data-open-comparison]').addEventListener('click', () => byId('dr-comparison').showModal());
        update();
    } else preview.disabled = false;
    root.querySelectorAll('[data-dismiss]').forEach(button =>
        button.addEventListener('click', () => button.closest('dialog').close()));

    let reviewed = null, sending = false;
    preview.addEventListener('click', () => {
        if (sending || review.open) return;
        reviewed = evidence();
        if (!reviewed) return;
        if (!reopen) {
            write('settlement', fields.Settlement.value.trim());
            write('note', fields.Note.value.trim());
            write('date', fields.RefundDate.value.split('-').reverse().join('.') + ' г.');
        }
        submit.disabled = true;
        fields.Confirmed.checked = false;
        review.showModal();
        review.scrollTop = 0;
    });
    fields.Confirmed.addEventListener('change', () => submit.disabled = sending || !fields.Confirmed.checked);
    form.addEventListener('submit', event => {
        if (sending || !review.open || !fields.Confirmed.checked || !reviewed || reviewed !== evidence()) {
            event.preventDefault();
            return;
        }
        sending = true;
        submit.disabled = true;
    });
})();
