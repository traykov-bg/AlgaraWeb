(() => {
    'use strict';
    function bindPayment(root) {
        const form = root.querySelector('[data-payment-form]');
        if (!form) return;
        const kind = form.querySelector('[name="Kind"]');
        const method = form.querySelector('[name="MethodN"]');
        const original = form.querySelector('[name="ReversesN"]');
        const paper = form.querySelector('[data-settlement-document]');
        const sourceLabel = form.querySelector('[data-source-label]');
        const [placeholder, ...options] = original.options;
        const limit = form.querySelector('[data-payment-limit]');
        const note = form.querySelector('[data-payment-note]');
        const warning = form.querySelector('[data-debt-warning]');
        const amount = form.querySelector('[name="Amount"]');
        const confirmDebt = form.querySelector('[name="ConfirmDebt"]');
        const correctionHint = form.querySelector('[data-correction-hint]');
        const preview = form.querySelector('[data-receipt-preview]');
        function updateConfirmation(cents) {
            if (!preview) return;
            preview.hidden = kind.value !== '0';
            const threshold = preview.querySelector('[data-receipt-threshold]');
            if (!threshold || preview.hidden) return;
            const valid = Number.isSafeInteger(cents) && cents > 0 && cents <= Number(preview.dataset.limitCents);
            const missing = Number(preview.dataset.shortfallCents) - cents;
            threshold.hidden = valid;
            preview.querySelector('[data-receipt-ready]').hidden = !valid || missing > 0;
            preview.querySelector('[data-receipt-wait]').hidden = !valid || missing <= 0;
            if (valid && missing > 0)
                preview.querySelector('[data-receipt-missing]').textContent = money(missing);
        }
        function money(cents) {
            const shown = (cents / 100).toFixed(2);
            return (document.documentElement.lang === 'en' ? shown : shown.replace('.', ',')) + ' €';
        }
        function updateAmount() {
            if (!warning && !preview) return;
            const value = amount.value.trim().replace(',', '.');
            const cents = /^(?:\d+(?:\.\d{0,2}0*)?|\.\d{1,2}0*)$/.test(value) ? Math.round(Number(value) * 100) : 0;
            updateConfirmation(cents);
            if (!warning) return;
            const source = original.selectedOptions[0];
            const threshold = source?.dataset.debtThreshold;
            const debt = kind.value === '1' && threshold && cents <= Number(source.dataset.correctionCents)
                ? cents - Number(threshold) : 0;
            const show = debt > 0;
            warning.hidden = !show;
            confirmDebt.checked = false;
            confirmDebt.disabled = !show;
            confirmDebt.required = show;
            if (show) warning.querySelector('[data-debt-amount]').textContent = money(debt);
        }
        const sync = () => {
            const correction = kind.value === '1';
            const reversal = correction || kind.value === '2';
            const needsMethod = kind.value === '0' || kind.value === '2';
            if (sourceLabel) sourceLabel.textContent = correction ? sourceLabel.dataset.original : sourceLabel.dataset.refund;
            if (paper) {
                paper.disabled = correction;
                paper.required = needsMethod;
                if (correction) paper.value = '';
                else if (paper.selectedOptions[0]?.dataset.kind !== kind.value || paper.selectedOptions[0]?.disabled) {
                    const choices = Array.from(paper.options).filter(o => !o.disabled && o.dataset.kind === kind.value);
                    paper.value = choices.length === 1 ? choices[0].value : '';
                }
            }
            form.querySelector('[data-payment-method]').hidden = !needsMethod;
            method.disabled = !needsMethod;
            method.required = needsMethod;
            if (correctionHint) correctionHint.hidden = !correction;
            form.querySelector('[data-reversal]').hidden = !reversal;
            original.disabled = !reversal;
            original.required = reversal;
            form.querySelector('[name="Note"]').required = reversal;
            if (note) note.textContent = reversal ? note.dataset.reason : note.dataset.note;
            if (reversal) {
                const selected = original.value;
                const eligible = options.filter(option => (correction ? option.dataset.canCorrect : option.dataset.canRefund) === 'true');
                original.replaceChildren(placeholder, ...eligible);
                original.value = eligible.some(option => option.value === selected) ? selected :
                    paper && !correction && eligible.length === 1 ? eligible[0].value : '';
            }
            if (limit) {
                const entry = original.selectedOptions[0];
                let value = !reversal ? (kind.value === '0' ? limit.dataset.balance : '') :
                    correction ? entry?.dataset.correctionLimit : entry?.dataset.refundLimit;
                if (paper && needsMethod) {
                    const target = paper.selectedOptions[0];
                    if (!paper.value) value = '';
                    else if (!reversal || !value || Number(target.dataset.availableCents) < Number(entry.dataset.refundCents))
                        value = target.dataset.available;
                }
                limit.textContent = value ? `${limit.dataset.label} ${value} €` : '';
                if (correction && entry?.dataset.method) limit.textContent += ' · ' + entry.dataset.method;
            }
            updateAmount();
        };
        paper?.addEventListener('change', () => {
            const target = paper.selectedOptions[0];
            if (target?.dataset.kind) kind.value = target.dataset.kind;
            sync();
        });
        amount?.addEventListener('input', updateAmount);
        kind.addEventListener('change', sync);
        original.addEventListener('change', sync);
        const panel = form.closest('details');
        if (panel && location.hash === '#payment-entry') panel.open = true;
        form.querySelector('[data-payment-return]')?.addEventListener('click', () => {
            panel.open = false;
            panel.querySelector('summary').focus();
        });
        sync();
    }
    bindPayment(document);
    document.addEventListener?.('admin:editor', event => bindPayment(event.detail.root));
    function bindStatus(root) {
        const statusForm = root.querySelector('[data-order-status-form]');
        if (!statusForm) return;
        const status = statusForm.querySelector('[name="status"]');
        const notices = Array.from(statusForm.querySelectorAll('[data-status-payment-notice]'));
        const exception = statusForm.querySelector('[data-payment-exception]');
        const reason = statusForm.querySelector('[name="paymentException"]');
        const label = statusForm.querySelector('[data-payment-exception-label]');
        const paymentError = statusForm.querySelector('[data-payment-error-status]');
        const delivery = statusForm.querySelector('[data-delivery-date]');
        const waybill = statusForm.querySelector('[data-waybill]');
        const number = waybill?.querySelector('input');
        const hint = statusForm.querySelector('[data-waybill-hint]');
        const save = statusForm.querySelector('[data-status-save]');
        const plan = statusForm.querySelector('[data-status-plan]');
        const syncStatus = () => {
            const tracking = status.value === '1' || status.value === '2';
            const same = statusForm.dataset?.currentStatus === status.value;
            const active = notices.find(notice => notice.dataset.statusPaymentNotice === status.value);
            const incomplete = statusForm.dataset?.waiting === 'true' && !same && ['2', '3'].includes(status.value);
            const block = incomplete || (!!active && !reason);
            if (waybill) {
                waybill.hidden = !tracking;
                number.disabled = !tracking;
            }
            if (hint) {
                hint.textContent = same && tracking
                    ? 'Може да запишете само номера. Статусът ще остане „' + status.selectedOptions[0].textContent + '“.'
                    : same ? 'Изберете „Потвърдена“, за да добавите и товарителница.'
                    : status.value === '1' ? 'Може да въведете номер сега или след потвърждаването.' : '';
                hint.hidden = !hint.textContent;
            }
            if (save) {
                const changed = tracking && number?.value.trim() && number.value.trim() !== number.dataset.original;
                save.disabled = block || (same && !changed);
                save.textContent = same && tracking ? 'Запиши товарителницата' :
                    ['Запиши промените', 'Потвърди поръчката', 'Отбележи изпращане', 'Отбележи доставка', 'Откажи поръчката'][status.value];
            }
            if (plan) {
                plan.hidden = status.value !== '1' || same;
                plan.disabled = plan.hidden || block;
            }
            const hasError = paymentError.dataset.paymentErrorStatus === status.value &&
                !!paymentError.querySelector('.field-validation-error');
            notices.forEach(notice => { notice.hidden = notice !== active || hasError; });
            exception.hidden = !active && !hasError;
            paymentError.hidden = !hasError;
            if (reason) {
                reason.disabled = !active;
                reason.required = !!active;
                if (active) label.textContent = active.dataset.reasonLabel;
            }
            delivery.hidden = status.value !== '3';
            delivery.querySelector('input').disabled = delivery.hidden;
            delivery.querySelector('input').required = !delivery.hidden;
        };
        number?.addEventListener('input', syncStatus);
        status.addEventListener('change', syncStatus);
        syncStatus();
    }
    bindStatus(document);
    document.addEventListener?.('admin:editor', event => bindStatus(event.detail.root));
    const error = Array.from(document.querySelectorAll('.input-validation-error, .validation-summary-errors, .field-validation-error[tabindex]'))
        .find(element => !element.closest('[hidden]') && !element.disabled);
    if (error) error.focus();
})();
