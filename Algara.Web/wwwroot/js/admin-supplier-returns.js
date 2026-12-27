(() => {
    'use strict';
    const form = document.querySelector('[data-sr-form]');
    if (!form) return;
    const find = name => form.querySelector('[data-sr-' + name + ']');
    const format = new Intl.NumberFormat('bg-BG', {minimumFractionDigits: 2, maximumFractionDigits: 2});
    const money = n => format.format(Number(n) / 100) + ' €';
    const rows = [...form.querySelectorAll('[data-sr-row]')];
    const submit = form.querySelector('button[type="submit"]');
    function refresh() {
        let total = 0n, note = 0n, units = 0, left = Number(form.dataset.unbilled), error = '';
        const used = new Map();
        for (const row of rows) {
            const field = row.querySelector('[data-sr-input]');
            const d = row.dataset;
            const count = Number(field.value);
            const valid = /^\d+$/.test(field.value) && count <= Number(d.qty);
            const combined = (used.get(d.stock) || 0) + count;
            used.set(d.stock, combined);
            const allowed = valid && combined <= Number(d.limit);
            field.setAttribute('aria-invalid', String(!allowed));
            const output = row.querySelector('[data-sr-amount]');
            if (!allowed) {
                error = valid ? 'Бройките за артикула надвишават свободните в склада или наличните след резервациите на сайта.'
                    : 'Проверете въведените бройки спрямо остатъка по реда.';
                output.textContent = '—';
                continue;
            }
            const qty = BigInt(d.qty);
            const value = (BigInt(d.gross) * BigInt(count) + qty / 2n) / qty;
            output.textContent = money(value);
            total += value;
            units += count;
            if (d.billed === '1') note += value;
            else left -= count;
        }
        const balance = find('balance');
        if (balance) {
            const due = BigInt(balance.dataset.due) - total;
            find('label').textContent = error ? 'Остатък' : due < 0n ? 'За получаване' : 'За плащане';
            balance.textContent = error ? '—' : money(due < 0n ? -due : due);
        }
        find('count').textContent = error ? '—' : units + ' бр.';
        find('left').textContent = error ? '—' : left + ' бр.';
        find('total').textContent = error ? '—' : money(total);
        find('note').textContent = error ? '—' : money(note);
        find('message').textContent = error || (!units ? 'Посочете поне една бройка за връщане.' :
            note ? 'Свържете полученото известие след връщането. Сумата се приспада само веднъж.' :
            'Върнатите бройки без фактура отпадат от следващото фактуриране.');
        submit.disabled = !!error || !units;
        find('summary').hidden = false;
    }
    form.addEventListener('input', refresh);
    window.addEventListener('pageshow', refresh);
    refresh();
})();
