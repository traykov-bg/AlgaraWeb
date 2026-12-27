(() => {
    'use strict';
    const form = document.getElementById('ss-form');
    if (!form) return;
    const field = id => document.getElementById('ss-' + id);
    const cents = text => {
        if (!/^\d{1,12}([,.]\d{1,2})?$/.test((text || '').trim())) return 0;
        return Math.round(Number(text.replace(',', '.')) * 100);
    };
    const fmt = new Intl.NumberFormat('bg-BG', {minimumFractionDigits: 2, maximumFractionDigits: 2});
    const euro = value => fmt.format(value / 100) + ' €';
    const claim = cents(form.dataset.claim);
    const target = field('target'), input = field('amount');
    function preview(reset) {
        const option = target?.selectedOptions[0];
        const due = target ? cents(option?.dataset.due) : claim;
        const limit = Math.min(due, claim, 99999999900);
        if (reset) input.value = (limit / 100).toFixed(2).replace('.', ',');
        const amount = cents(input.value);
        const valid = amount > 0 && amount <= limit;
        if (target) {
            field('name').textContent = option?.dataset.name || '';
            field('due').textContent = euro(due);
            field('left').textContent = valid ? euro(due - amount) : '—';
        }
        field('value').textContent = valid ? euro(amount) : '—';
        field('claim').textContent = valid ? euro(claim - amount) : '—';
        field('error').textContent = valid ? '' : limit > 0 ? 'Въведете сума от 0,01 € до ' + euro(limit) + '.' : 'Изберете задължение.';
        field('error').hidden = valid;
        form.querySelector('button[type="submit"]').disabled = !valid;
    }
    input.addEventListener('input', () => preview(false));
    target?.addEventListener('change', () => preview(true));
    preview(false);
})();
