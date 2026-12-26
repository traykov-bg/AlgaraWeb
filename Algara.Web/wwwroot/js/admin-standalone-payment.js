(() => {
    'use strict';

    function preview(text, due) {
        const match = /^(\d{1,17})(?:[.,](\d{1,2}))?$/.exec(text.trim());
        if (!match || !Number.isSafeInteger(due) || due <= 0) return null;
        const amount = Number(match[1]) * 100 + Number((match[2] || '').padEnd(2, '0'));
        if (amount <= 0 || amount > 99999999900) return null;
        return due - amount;
    }

    if (typeof module !== 'undefined') module.exports = { preview };
    if (typeof document === 'undefined') return;

    const en = document.documentElement.lang === 'en';
    const currency = new Intl.NumberFormat(en ? 'en-IE' : 'bg-BG', { style: 'currency', currency: 'EUR' });
    const display = (form) => {
        const amount = form.elements.namedItem('amount');
        const status = form.querySelector('[data-payment-preview]');
        const due = Number(form.dataset.due);
        const remaining = preview(amount.value, due);
        const invalid = remaining === null || remaining < 0;
        amount.setAttribute('aria-invalid', String(invalid && amount.value !== ''));
        status.classList.toggle('text-danger', invalid);
        if (amount.value === '') status.textContent = '';
        else if (remaining === null) status.textContent = en
            ? 'Enter a positive amount up to €999,999,999 with no more than two decimal places.'
            : 'Въведете положителна сума до 999 999 999 € с най-много два знака след запетаята.';
        else if (remaining < 0) status.textContent = (en ? 'The amount exceeds the balance of ' : 'Сумата надвишава остатъка от ') + currency.format(due / 100);
        else status.textContent = (en ? 'Remaining after payment ' : 'Остатък след плащането ') + currency.format(remaining / 100);
        form.querySelector('[type=submit]').disabled = invalid;
        return !invalid;
    };

    // Results are replaced after filtering. The active form also moves into a dialog.
    document.addEventListener('input', event => {
        const form = event.target.closest('[data-standalone-payment]');
        if (form) display(form);
    });
    document.addEventListener('click', event => {
        const fill = event.target.closest('[data-pay-balance]');
        if (fill) {
            const form = fill.closest('[data-standalone-payment]');
            const input = form.elements.namedItem('amount');
            const value = (Number(form.dataset.due) / 100).toFixed(2);
            input.value = en ? value : value.replace('.', ',');
            display(form);
            input.focus();
        }
    });
    document.addEventListener('submit', event => {
        const form = event.target;
        if (!form.matches('[data-standalone-payment]')) return;
        if (!display(form)) event.preventDefault();
    });
})();
