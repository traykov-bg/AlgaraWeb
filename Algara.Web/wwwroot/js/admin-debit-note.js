(() => {
    'use strict';

    function cents(text) {
        const match = /^(\d{1,7})(?:[.,](\d{1,2}))?$/.exec(text.trim());
        return match ? Number(match[1]) * 100 + Number((match[2] || '').padEnd(2, '0')) : 0;
    }

    // Subtract the remaining gross amount once. A previous credit need not divide evenly by quantity.
    function increase(price, quantity, amount) {
        const value = cents(price) * quantity - amount;
        return quantity > 0 && value > 0 ? value : 0;
    }

    function summary(changes, current, due) {
        const total = changes.reduce((sum, change) => sum + change, 0);
        const net = Math.round(total * 5 / 6);
        const valid = changes.length > 0 && changes.length <= 100 && changes.every(c => c > 0)
            && current >= 0 && current + total <= 99999999900;
        return { total, net, vat: total - net, after: due + total, valid };
    }

    function repeatedService(names, previous) {
        const normalize = name => name.trim().replace(/\s+/g, ' ').toLocaleLowerCase('bg-BG');
        const seen = new Set(previous.map(normalize));
        for (const name of names.map(normalize)) {
            if (name && seen.has(name)) return true;
            seen.add(name);
        }
        return false;
    }

    if (typeof module !== 'undefined') module.exports = { cents, increase, summary, repeatedService };
    if (typeof document === 'undefined') return;

    document.querySelectorAll('[data-debit-print]').forEach(button => button.addEventListener('click', () => window.print()));
    const confirm = document.querySelector('[data-debit-confirm]');
    if (confirm) {
        const checked = confirm.elements.confirmed;
        const issue = confirm.querySelector('button[type="submit"]');
        function reset() {
            checked.checked = false;
            issue.disabled = true;
        }
        reset();
        window.addEventListener('pageshow', reset);
        checked.addEventListener('change', () => { issue.disabled = !checked.checked; });
        confirm.addEventListener('submit', event => {
            if (!checked.checked || issue.disabled) event.preventDefault();
            issue.disabled = true;
        });
        document.querySelector('[data-debit-edit]').addEventListener('click', () => {
            document.querySelector('[data-sale-preview]').remove();
            document.querySelector('[data-debit-editor]').hidden = false;
            document.querySelector('[data-debit-heading]').textContent = 'Дебитно известие';
            window.scrollTo(0, 0);
        });
    }

    const form = document.querySelector('[data-debit-form]');
    const preview = form?.querySelector('button[type="submit"]');
    if (!preview) return;
    const field = key => form.querySelector(`[data-${key}]`);
    const rows = [...form.querySelectorAll('[data-source]')].filter(row => row.querySelector('[data-price]'));
    const previous = JSON.parse(form.dataset.previous);
    const current = Number(form.dataset.current), due = Number(form.dataset.due);
    const format = new Intl.NumberFormat('bg-BG', { minimumFractionDigits: 2, maximumFractionDigits: 2 });
    const money = value => format.format(value / 100) + ' €';
    const services = field('services');
    const add = field('add-service');

    function refresh() {
        const changes = [], names = [];
        let message = '';
        for (const row of rows) {
            const checked = row.querySelector('[data-mark]').checked;
            const source = row.querySelector('[data-id]'), price = row.querySelector('[data-price]');
            const diff = row.querySelector('[data-diff]');
            source.disabled = price.disabled = !checked;
            if (!checked) {
                price.value = price.dataset.initial;
                price.removeAttribute('aria-invalid');
                diff.textContent = '—';
                continue;
            }
            const prefix = `Lines[${changes.length}]`;
            source.name = prefix + '.SourceInvoiceItemN';
            price.name = prefix + '.Price';
            const amount = increase(price.value, Number(row.dataset.quantity), Number(row.dataset.amount));
            diff.textContent = amount ? '+' + money(amount) : '—';
            price.setAttribute('aria-invalid', String(!amount));
            if (!amount) message = 'Въведете по-висока цена с до два знака след запетаята.';
            changes.push(amount);
        }
        for (const row of services.querySelectorAll('[data-service]')) {
            const name = row.querySelector('[data-name]'), price = row.querySelector('[data-price]');
            const prefix = `Lines[${changes.length}]`;
            name.name = prefix + '.Name';
            price.name = prefix + '.Price';
            const amount = cents(price.value);
            names.push(name.value);
            if (!name.value.trim()) message ||= 'Опишете всяка допълнителна услуга.';
            if (!amount) message ||= 'Въведете положителна сума за всяка услуга с до два знака след запетаята.';
            price.setAttribute('aria-invalid', String(!amount));
            changes.push(amount);
        }

        const result = summary(changes, current, due);
        if (!changes.length) message = 'Изберете ред за увеличение или добавете услуга.';
        else if (changes.length > 100) message = 'Може да включите до 100 реда.';
        else if (!result.valid) message ||= 'Стойността след увеличението трябва да е до 999 999 999 €.';
        if (!form.elements.Reason.value.trim()) message ||= 'Посочете основание за увеличението.';
        if (!form.elements.TaxDate.validity.valid) message ||= 'Проверете датата на основанието.';
        if (!form.elements.MethodN.value) message ||= 'Изберете начин на плащане.';

        field('net').textContent = money(result.net);
        field('vat').textContent = money(result.vat);
        field('total').textContent = money(result.total);
        field('increase').textContent = '+' + money(result.total);
        field('after').textContent = money(result.after);
        field('debit-message').textContent = message;
        field('debit-message').hidden = !message;
        field('duplicate').hidden = !repeatedService(names, previous);
        field('clear').disabled = changes.length === 0;
        add.disabled = changes.length >= 100;
        preview.disabled = !!message;
    }

    form.addEventListener('input', refresh);
    form.addEventListener('change', event => {
        refresh();
        if (event.target.matches('[data-mark]:checked')) {
            const price = event.target.closest('[data-source]').querySelector('[data-price]');
            price.focus();
            price.select();
        }
    });
    add.addEventListener('click', () => {
        services.append(field('service-template').content.cloneNode(true));
        refresh();
        services.lastElementChild.querySelector('[data-name]').focus();
    });
    services.addEventListener('click', event => {
        const remove = event.target.closest('[data-remove]');
        if (!remove) return;
        remove.closest('[data-service]').remove();
        refresh();
        add.focus();
    });
    field('clear').addEventListener('click', () => {
        for (const row of rows) row.querySelector('[data-mark]').checked = false;
        services.replaceChildren();
        refresh();
    });
    form.addEventListener('submit', event => {
        refresh();
        if (preview.disabled) event.preventDefault();
        preview.disabled = true;
    });
    window.addEventListener('pageshow', refresh);
    refresh();
})();
