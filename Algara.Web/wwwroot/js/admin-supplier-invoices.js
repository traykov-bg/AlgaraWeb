(() => {
    'use strict';
    // Admin forms use the Bulgarian binding culture, including for a decimal point typed on a keypad.
    const normalize = event => {
        for (const field of event.currentTarget.querySelectorAll('input[inputmode="decimal"]'))
            field.value = field.value.trim().replace('.', ',');
    };
    document.querySelector('#payment')?.addEventListener('submit', normalize);

    const confirmation = document.querySelector('[data-si-confirm]');
    if (confirmation) {
        const check = confirmation.elements.confirmed;
        const save = confirmation.querySelector('button[type="submit"]');
        function reset() {
            check.checked = false;
            save.disabled = true;
        }
        reset();
        window.addEventListener('pageshow', reset);
        check.addEventListener('change', () => { save.disabled = !check.checked; });
        confirmation.addEventListener('submit', event => {
            if (!check.checked || save.disabled) event.preventDefault();
            save.disabled = true;
        });
    }

    const form = document.querySelector('[data-si-editor]');
    if (!form) return;

    const mode = form.dataset.mode;
    const gross = form.querySelector('[name="Input.Gross"]');
    const message = form.querySelector('[data-si-match]');
    const preview = form.querySelector('[data-si-review]');
    const format = new Intl.NumberFormat('bg-BG', { minimumFractionDigits: 2, maximumFractionDigits: 2 });
    const money = n => format.format(Number(n) / 100) + ' €';

    // Match the server's allocation of remaining net and gross cents independently.
    const share = (amount, units, count) => (amount * units + count / 2n) / count;
    function cents(text) {
        const match = /^(\d{1,9})(?:[,.](\d{1,2}))?$/.exec(text.trim());
        if (!match) return null;
        const value = BigInt(match[1]) * 100n + BigInt((match[2] || '').padEnd(2, '0'));
        return value <= 99999999900n ? value : null;
    }

    function line(row) {
        const text = row.querySelector('[data-si-value]').value.trim();
        const data = row.dataset;
        if (mode === 'return') return [-BigInt(data.net), -BigInt(data.net) - BigInt(data.vat)];
        if (mode === 'goods') {
            if (!/^\d+$/.test(text)) return null;
            const qty = BigInt(text);
            if (!qty) return [0n, 0n];
            const left = BigInt(data.remaining);
            if (qty > left) return null;
            const net = BigInt(data.net);
            return [share(net, qty, left), share(net + BigInt(data.vat), qty, left)];
        }
        if (mode !== 'expense' && !text) return [0n, 0n];
        const value = cents(text);
        if (value === null || (mode === 'expense' && !value)) return null;
        if (!value) return [0n, 0n];
        if (mode === 'credit') {
            const remaining = BigInt(data.net);
            if (value > remaining) return null;
            return [-value, -value - share(BigInt(data.vat), value, remaining)];
        }
        const rate = mode === 'expense' ? row.querySelector('[data-si-rate]').value : data.rate;
        return [value, value + share(value, BigInt(rate), 100n)];
    }

    function refresh() {
        let net = 0n, total = 0n, invalid = false;
        for (const row of form.querySelectorAll('[data-si-row]')) {
            const amounts = line(row);
            if (!amounts) { invalid = true; break; }
            net += amounts[0];
            total += amounts[1];
        }
        const entered = cents(gross.value);
        const expected = total < 0n ? -total : total;
        const matches = !invalid && expected > 0n && entered === expected;
        form.querySelector('[data-si-net]').textContent = invalid ? '—' : money(net);
        form.querySelector('[data-si-vat]').textContent = invalid ? '—' : money(total - net);
        form.querySelector('[data-si-gross]').textContent = invalid ? '—' : money(total);
        message.textContent = invalid
            ? (mode === 'goods' ? 'Проверете бройките спрямо остатъка по всеки ред.' :
                mode === 'credit' ? 'Проверете сумите и остатъка за кредитиране.' : 'Проверете сумите без ДДС по редовете.')
            : !expected ? 'Попълнете поне един ред с положителна стойност.'
            : !entered ? 'Въведете сумата с ДДС от оригинала.'
            : matches ? 'Сумата съвпада с оригинала.'
            : 'Разлика с оригинала ' + money(entered > expected ? entered - expected : expected - entered) + '.';
        message.classList.toggle('si-match', matches);
        preview.disabled = !matches;
    }

    if (mode === 'expense') {
        const container = form.querySelector('[data-si-expenses]');
        const add = form.querySelector('[data-si-add]');
        function reorder() {
            const rows = container.querySelectorAll('[data-si-row]');
            rows.forEach((row, i) => {
                row.querySelector('[data-si-ordinal]').textContent = 'Ред ' + (i + 1);
                row.querySelector('[data-si-remove]').hidden = rows.length === 1;
                for (const control of row.querySelectorAll('input, select, label')) {
                    if (control.name) control.name = control.name.replace(/Rows\[\d+\]/, 'Rows[' + i + ']');
                    if (control.id) control.id = control.id.replace(/Rows_\d+__/, 'Rows_' + i + '__');
                    if (control.htmlFor) control.htmlFor = control.htmlFor.replace(/Rows_\d+__/, 'Rows_' + i + '__');
                }
            });
            add.disabled = rows.length >= 100;
        }
        add.hidden = false;
        add.addEventListener('click', () => {
            if (add.disabled) return;
            const row = container.querySelector('[data-si-row]').cloneNode(true);
            for (const input of row.querySelectorAll('input, select')) {
                input.value = input.tagName === 'SELECT' ? '20' : '';
                input.classList.remove('input-validation-error');
                input.removeAttribute('aria-invalid');
            }
            container.append(row);
            reorder();
            refresh();
            row.querySelector('input').focus();
        });
        container.addEventListener('click', e => {
            const button = e.target.closest('[data-si-remove]');
            if (!button || container.querySelectorAll('[data-si-row]').length < 2) return;
            button.closest('[data-si-row]').remove();
            reorder();
            refresh();
            add.focus();
        });
        reorder();
    }

    form.addEventListener('submit', normalize);
    form.addEventListener('input', refresh);
    form.addEventListener('change', refresh);
    refresh();
    form.querySelector('[data-si-totals]').hidden = false;
})();
