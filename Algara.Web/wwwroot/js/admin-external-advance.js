(() => {
    'use strict';

    function cents(value) {
        const parts = /^(\d{1,12})(?:[,.](\d{1,2}))?$/.exec(value);
        return parts ? Number(parts[1]) * 100 + Number((parts[2] || '').padEnd(2, '0')) : null;
    }

    function breakdown(value) {
        const amount = cents(value);
        if (amount === null) return null;
        const net = Math.round(amount * 5 / 6);
        return { amount, net, vat: amount - net };
    }

    const money = n => (n / 100).toFixed(2).replace('.', ',');
    const formats = { pdf: 'application/pdf', png: 'image/png', jpg: 'image/jpeg', jpeg: 'image/jpeg', webp: 'image/webp' };
    function fileType(file) {
        const match = /\.(pdf|png|jpe?g|webp)$/i.exec(file.name);
        const expected = match && formats[match[1].toLowerCase()];
        return expected && file.type?.toLowerCase() === expected ? expected : null;
    }

    // Invoice totals are computed before deducting the exact net and gross of each advance.
    function saleTotals(gross, credits, advance, advanceNet) {
        const sale = gross - credits;
        const amount = sale - advance;
        const net = Math.round(sale * 5 / 6) - advanceNet;
        return { amount, net, vat: amount - net };
    }

    function updateLines(lines, corrections) {
        const remaining = new Map(lines.map(line => [line.dataset.saleLine, {
            amount: Number(line.dataset.value), quantity: Number(line.dataset.quantity), invalid: false
        }]));
        // Replay in receipt number order. A return must match its share of the value still on the line.
        for (const credit of corrections) {
            const row = remaining.get(credit.item);
            if (!row) return false;
            const count = Number(credit.quantity), value = Number(credit.value);
            if (count > 0 && row.quantity > 0) {
                const unit = Math.floor(row.amount / row.quantity);
                const share = unit * count + Math.round((row.amount % row.quantity) * count / row.quantity);
                row.invalid ||= count > row.quantity || value !== share;
            }
            row.quantity -= count;
            row.amount -= value;
            row.invalid ||= row.quantity < 0 || row.amount < 0 || (row.quantity === 0 && row.amount > 0);
        }
        let valid = true;
        for (const line of lines) {
            const { amount, quantity, invalid } = remaining.get(line.dataset.saleLine);
            line.toggleAttribute('data-invalid', invalid);
            line.querySelector('dt del').hidden = quantity === Number(line.dataset.quantity);
            line.querySelector('dd del').hidden = amount === Number(line.dataset.value);
            line.querySelector('[data-quantity-left]').textContent = String(quantity);
            line.querySelector('[data-value-left]').textContent = money(amount) + ' €';
            if (invalid) valid = false;
        }
        return valid;
    }

    function saleReview(form, date, changed) {
        const method = form.elements.namedItem('methodN');
        const comparison = form.closest('.external-sale').querySelector('[data-sale-comparison]');
        const summary = key => comparison.querySelector(key);
        const deposit = form.querySelector('[name="advanceCheck"]');
        const lines = Array.from(comparison.querySelectorAll('[data-sale-line]'));
        const credits = Array.from(form.querySelectorAll('[data-credit]'), row => ({
            row, controls: Array.from(row.querySelectorAll('input')),
            included: summary('[data-included="' + row.dataset.credit + '"]'),
            pending: summary('[data-pending="' + row.dataset.credit + '"]')
        })).sort((a, b) => Number(a.row.dataset.credit) - Number(b.row.dataset.credit));
        let lastDate = date.value, lastFile;
        method.addEventListener('change', changed);
        for (const radio of form.querySelectorAll('input[type=radio]'))
            radio.addEventListener('change', changed);

        return function review(selected, totals, errors) {
            const validDate = !errors.has(date);
            const reset = lastDate !== date.value || (lastFile && lastFile !== selected);
            lastDate = date.value;
            lastFile = selected;
            if (!method.value) errors.set(method, 'Изберете начина на плащане от фактурата.');
            const corrections = [];
            let waiting = false, pending = false, included = 0, pendingAmount = 0;
            if (deposit) {
                const choice = form.elements.namedItem('advanceCheck').value;
                form.querySelector('[data-advance-link]').hidden = choice !== 'external';
                waiting = choice !== 'none';
                if (waiting) errors.set(deposit, choice === 'external'
                    ? 'Първо свържете издадената авансова фактура с плащането.'
                    : 'Проверете дали има издадена авансова фактура за капарото.');
            }
            for (const credit of credits) {
                const { row, controls } = credit;
                const later = validDate && row.dataset.date > date.value;
                row.querySelector('[data-missing-date]').hidden = validDate;
                row.querySelector('[data-later]').hidden = !later;
                row.querySelector('[data-options]').hidden = !validDate || later;
                for (const input of controls) {
                    input.disabled = !validDate || later;
                    if (reset || input.disabled) input.checked = false;
                }
                const value = later ? 'pending' : controls.find(input => input.checked)?.value;
                credit.included.hidden = value !== 'included';
                credit.pending.hidden = value !== 'pending';
                if (value === 'included') {
                    corrections.push(row.dataset);
                    included += Number(row.dataset.value);
                } else if (value === 'pending') {
                    pending = true;
                    pendingAmount += Number(row.dataset.value);
                } else {
                    waiting = true;
                    errors.set(row, 'Отбележете кои кредитни разписки са включени в оригинала.');
                }
            }
            summary('[data-pending-list]').hidden = !pending;
            const invalidLine = !updateLines(lines, corrections);
            const data = form.dataset;
            const expected = saleTotals(Number(data.gross), included, Number(data.advance), Number(data.advanceNet));
            const invalid = invalidLine || Number(data.gross) <= included || expected.net < 0 || expected.vat < 0;
            if (!waiting && invalid) errors.set(comparison, invalidLine
                ? 'Проверете количествата и намаленията по отбелязаните редове.'
                : 'Проверете стойността на продажбата, авансите и ДДС след корекциите.');
            for (const key of ['net', 'vat', 'amount']) {
                const target = key === 'amount' ? 'total' : key;
                summary('[data-sale-' + target + ']').textContent = waiting || invalid ? '—' : money(expected[key]) + ' €';
            }
            const result = waiting || invalid ? null : expected;
            summary('[data-pending-warning]').hidden = !result || pendingAmount <= result.amount;
            summary('[data-match]').textContent = result && totals?.amount === result.amount ? '✓ Сумите съвпадат' : '';
            return result;
        };
    }

    function bind(form) {
        const find = key => form.querySelector(key);
        const field = name => form.elements.namedItem(name);
        const number = field('number'), date = field('invoiceDate'), amount = field('amount');
        const file = field('original'), confirm = field('confirmed');
        const review = form.dataset.gross ? saleReview(form, date, changed) : null;
        const zero = field('zeroConfirmed');
        const expected = review ? null : cents(form.dataset.expected);
        const reason = field('reason');
        const kind = reason ? 'известието' : 'фактурата';
        const note = reason ? { amount: expected, net: cents(form.dataset.noteNet), vat: cents(form.dataset.noteVat) } : null;
        const match = note && form.closest('.external-credit-note').querySelector('[data-note-match]');
        const checkUrl = form.dataset.checkNumber;
        const previousError = form.closest('.external-editor')?.querySelector?.('[data-registration-error]');
        const status = find('[data-check]'), submit = find('[type=submit]');
        const attachment = find('[data-attachment]'), preview = find('[data-file-preview]');
        const remove = find('[data-file-remove]'), caption = find('[data-file-name]');
        const originalLabel = caption.textContent;
        const errors = new Map();
        let url, lookup;

        const validNumber = value => /^\d{10}$/.test(value) && value !== '0000000000';

        async function checkNumber() {
            const value = number.value;
            lookup = null;
            if (!checkUrl || !validNumber(value)) return;
            const current = lookup = { pending: true };
            try {
                const response = await fetch(checkUrl + '?number=' + encodeURIComponent(value), {
                    cache: 'no-store', signal: AbortSignal.timeout(5000)
                });
                if (response.ok) current.available = (await response.json()).available;
            } catch {
                // The server also checks uniqueness inside the registration transaction.
            }
            if (lookup !== current) return;
            current.pending = false;
            validate();
        }

        function validate() {
            const selected = file.files[0];
            const totals = breakdown(amount.value);
            errors.clear();
            if (!number.value)
                errors.set(number, 'Въведете номера на ' + kind + '.');
            else if (!validNumber(number.value))
                errors.set(number, 'Въведете 10-цифрения номер от оригинала с водещите нули.');
            else if (lookup?.available === false)
                errors.set(number, '№' + number.value + ' вече е използван за фактура или известие на фирмата.');
            if (!date.value)
                errors.set(date, 'Въведете датата на ' + kind + ' от оригинала.');
            else if (date.value < date.min || date.value > date.max)
                errors.set(date, 'Сверете датата от оригинала. Допустимият период е от ' +
                    date.min.split('-').reverse().join('.') + ' до ' + date.max.split('-').reverse().join('.') + ' г.');
            if (reason && (!reason.value.trim() || reason.value.trim().length > 500))
                errors.set(reason, 'Въведете основанието от кредитното известие до 500 знака.');
            const sale = review?.(selected, totals, errors);
            // The final correction uses the exact remaining basis and VAT of the invoice.
            const frozen = note || sale;
            const display = frozen && totals?.amount === frozen.amount ? frozen : totals;
            find('[data-net]').value = display ? money(display.net) : '';
            find('[data-vat]').value = display ? money(display.vat) : '';
            if (note && !totals?.amount)
                errors.set(amount, 'Въведете намалението като положителна сума до втория знак след запетаята.');
            else if (note && totals.amount !== expected)
                errors.set(amount, 'Разлика ' + money(Math.abs(totals.amount - expected)) + ' €. Цялото намаление е ' + money(expected) + ' €.');
            else if (!amount.value)
                errors.set(amount, 'Въведете общата сума с ДДС.');
            else if (review && !totals)
                errors.set(amount, 'Въведете общата сума с ДДС до втория знак след запетаята.');
            else if (sale && totals.amount !== sale.amount)
                errors.set(amount, 'Разлика ' + money(Math.abs(totals.amount - sale.amount)) + ' €. По разписката очакваме ' +
                    money(sale.amount) + ' € с ДДС. Сверете оригинала и приспаданията.');
            else if (!review && !note && (totals?.amount !== expected || !expected))
                errors.set(amount, 'Сумата трябва да съвпада с цялото плащане №' + form.dataset.payment + ' от ' + money(expected) + ' €.');
            if (selected && (!fileType(selected) || !selected.size || selected.size > 5 * 1024 * 1024))
                errors.set(file, 'Изберете PDF, JPEG, PNG или WebP до 5 MB.');
            if (note) {
                match.textContent = errors.has(amount) ? 'Проверете размера на намалението.' : '✓ Сумите съвпадат';
                match.classList.toggle('bad', errors.has(amount));
                find('[data-file-error]').textContent = errors.get(file) || '';
            }
            for (const input of [number, date, amount, file, reason].filter(Boolean)) {
                input.setCustomValidity(errors.get(input) || '');
                input.setAttribute('aria-invalid', String(errors.has(input) || (input === file && !selected)));
            }
            const valid = !errors.size && !lookup?.pending;
            status.classList.toggle('bad', errors.size > 0);
            let message = !number.value && !date.value
                ? 'Въведете номера и датата на ' + kind + '.'
                : errors.values().next().value;
            if (!message && lookup?.pending) message = 'Проверка на номера…';
            if (!message && Number(number.value) > Number(form.dataset.counter)) {
                const next = Number(number.value) + 1;
                message = number.value === '9999999999'
                    ? 'При запис ще се изчерпи номерацията на фактурите и известията.'
                    : 'При запис номерацията на фактурите и известията ще продължи от №' + String(next).padStart(10, '0') + '.';
            }
            if (!message && lookup && lookup.available !== true) message = 'Номерът ще бъде проверен при запис.';
            if (!message && (review || note)) {
                const last = Number(form.dataset.counter);
                message = last === 9999999999 ? 'Номерацията е изчерпана.' :
                    'Последният номер се запазва. Следващ номер №' + String(last + 1).padStart(10, '0') + '.';
            }
            status.textContent = message || (valid ? 'Сумата съвпада с плащане №' + form.dataset.payment + '.' : '');
            confirm.closest('label').hidden = !selected || errors.has(file);
            confirm.disabled = !selected || !valid;
            if (zero) {
                zero.required = sale?.amount === 0;
                zero.closest('label').hidden = !zero.required || confirm.closest('label').hidden;
                zero.disabled = confirm.disabled || !zero.required;
            }
            submit.disabled = confirm.disabled || !confirm.checked || !!(zero?.required && !zero.checked);
            return !submit.disabled;
        }

        function changed() {
            confirm.checked = false;
            if (zero) zero.checked = false;
            validate();
        }
        function clearPreview() {
            if (url) URL.revokeObjectURL(url);
            url = null;
            preview.removeAttribute('href');
            preview.hidden = true;
        }
        function refreshFile() {
            clearPreview();
            changed();
            const selected = file.files[0];
            caption.textContent = selected ? selected.name : originalLabel;
            remove.hidden = !selected;
            attachment.classList.toggle('attached', !!selected && !errors.has(file));
            if (selected && !errors.has(file) && typeof URL.createObjectURL === 'function') {
                url = URL.createObjectURL(new Blob([selected], { type: fileType(selected) }));
                preview.href = url;
                preview.hidden = false;
            }
        }

        number.addEventListener('input', () => {
            if (previousError) previousError.hidden = true;
            checkNumber();
            changed();
        });
        for (const input of [date, amount, reason].filter(Boolean)) {
            input.addEventListener('input', changed);
            input.addEventListener('change', changed);
        }
        file.addEventListener('change', refreshFile);
        confirm.addEventListener('change', validate);
        zero?.addEventListener('change', validate);
        remove.addEventListener('click', () => {
            file.value = '';
            refreshFile();
            file.focus();
        });
        form.addEventListener('submit', event => { if (!validate()) event.preventDefault(); });
        window.addEventListener('pagehide', clearPreview);
        window.addEventListener('pageshow', event => {
            if (event.persisted) {
                checkNumber();
                refreshFile();
            }
        });
        checkNumber();
        refreshFile();
        attachment.classList.add('enhanced');
        file.classList.add('visually-hidden');
    }

    if (typeof module !== 'undefined') module.exports = { breakdown, saleTotals, bind };
    if (typeof document !== 'undefined') {
        const form = document.querySelector('[data-external-advance], [data-external-sale], [data-external-credit-note]');
        if (form) bind(form);
    }
})();
