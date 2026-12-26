(() => {
    'use strict';

    function preview(text, orders) {
        const match = /^(\d{1,17})(?:[.,](\d{1,2}))?$/.exec(text.trim());
        if (!match) return null;
        let left = Number(match[1]) * 100 + Number((match[2] || '').padEnd(2, '0'));
        if (left <= 0 || left > 99999999900) return null;
        const parts = [];
        let due = 0;
        // The server supplies orders in creation order, with the order number breaking ties.
        for (const order of orders) {
            if (!Number.isSafeInteger(order.due) || order.due < 0) return null;
            const share = Math.min(left, order.due);
            if (share > 0) parts.push({ order, share });
            left -= share;
            due += order.due - share;
        }
        return left || !Number.isSafeInteger(due) ? null : { parts, due };
    }

    if (typeof module !== 'undefined') module.exports = { preview };
    if (typeof document === 'undefined') return;

    const form = document.querySelector('[data-combined-payment]');
    if (!form) return;
    const orders = Array.from(form.closest('#combined-payments').querySelectorAll('[data-payment-order]'), row => ({
        n: row.dataset.paymentOrder, placed: row.dataset.placed, due: Number(row.dataset.due)
    }));
    const amount = form.elements.namedItem('Amount');
    const submit = form.querySelector('button[type="submit"]');
    const display = form.querySelector('[data-distribution]');
    const currency = new Intl.NumberFormat('bg-BG', { style: 'currency', currency: 'EUR' });
    const euro = cents => currency.format(cents / 100);
    function show() {
        const result = preview(amount.value, orders);
        display.replaceChildren();
        submit.disabled = !result;
        amount.setAttribute('aria-invalid', String(!result && amount.value !== ''));
        if (!result) {
            if (amount.value !== '') display.textContent = 'Въведете положителна сума до общия остатък с най-много два знака след запетаята.';
            return;
        }
        for (const { order, share } of result.parts) {
            const row = document.createElement('div');
            row.className = 'py-2 border-bottom';
            row.textContent = 'Поръчка №' + order.n + ' от ' + order.placed + ' · ' + euro(share) +
                ' · След плащането остават ' + euro(order.due - share);
            display.append(row);
        }
        const total = document.createElement('strong');
        total.textContent = 'Общ остатък ' + euro(result.due);
        display.append(total);
    }
    amount.addEventListener('input', show);
    show();
})();
