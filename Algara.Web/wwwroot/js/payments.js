(() => {
    'use strict';
    const form = document.querySelector('[data-payment-form]');
    if (form) {
        const kind = form.querySelector('[name="Kind"]');
        const method = form.querySelector('[name="MethodN"]');
        const original = form.querySelector('[name="ReversesN"]');
        const [placeholder, ...options] = original.options;
        const sync = () => {
            const correction = kind.value === '1';
            const reversal = correction || kind.value === '2';
            form.querySelector('[data-payment-method]').hidden = correction;
            method.disabled = correction;
            method.required = !correction;
            form.querySelector('[data-reversal]').hidden = !reversal;
            original.disabled = !reversal;
            original.required = reversal;
            form.querySelector('[name="Note"]').required = reversal;
            if (reversal) {
                const selected = original.value;
                const eligible = options.filter(option => (correction ? option.dataset.canCorrect : option.dataset.canRefund) === 'true');
                original.replaceChildren(placeholder, ...eligible);
                original.value = eligible.some(option => option.value === selected) ? selected : '';
            }
        };
        kind.addEventListener('change', sync);
        sync();
    }
    const statusForm = document.querySelector('[data-order-status-form]');
    if (statusForm) {
        const status = statusForm.querySelector('[name="status"]');
        const notices = Array.from(statusForm.querySelectorAll('[data-status-payment-notice]'));
        const exception = statusForm.querySelector('[data-payment-exception]');
        const reason = statusForm.querySelector('[name="paymentException"]');
        const label = statusForm.querySelector('[data-payment-exception-label]');
        const paymentError = statusForm.querySelector('[data-payment-error-status]');
        const delivery = statusForm.querySelector('[data-delivery-date]');
        const syncStatus = () => {
            const active = notices.find(notice => notice.dataset.statusPaymentNotice === status.value);
            const hasError = paymentError.dataset.paymentErrorStatus === status.value &&
                !!paymentError.querySelector('.field-validation-error');
            notices.forEach(notice => { notice.hidden = notice !== active || hasError; });
            exception.hidden = !active && !hasError;
            paymentError.hidden = !hasError;
            if (reason) {
                reason.disabled = !active;
                if (active) label.textContent = active.dataset.reasonLabel;
            }
            delivery.hidden = status.value !== '3';
            delivery.querySelector('input').disabled = delivery.hidden;
        };
        status.addEventListener('change', syncStatus);
        syncStatus();
    }
    const error = Array.from(document.querySelectorAll('.input-validation-error, .validation-summary-errors, .field-validation-error[tabindex]'))
        .find(element => !element.closest('[hidden]') && !element.disabled);
    if (error) error.focus();
})();
