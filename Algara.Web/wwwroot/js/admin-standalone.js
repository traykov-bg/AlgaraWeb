(() => {
    'use strict';

    // Keep monetary arithmetic in cents, with the same per-unit discount and tax rounding as the server.
    function cents(value) {
        const match = /^(\d{1,6})(?:[.,](\d{1,2}))?$/.exec(String(value).trim());
        return match ? Number(match[1]) * 100 + Number((match[2] || '').padEnd(2, '0')) : NaN;
    }
    function calculate(price, discount, quantity) {
        const raw = cents(price), off = cents(discount);
        if (!Number.isFinite(raw) || !(off <= 10000) || !/^\d{1,4}$/.test(quantity) || +quantity < 1) return null;
        const unit = Math.floor((raw * (10000 - off) + 5000) / 10000);
        return { unit, total: unit * quantity };
    }
    function basis(total) { return Math.floor((total * 5 + 3) / 6); }
    // A partial request already represents the outstanding amount. Only a full
    // order proforma includes the original value and a separate payment credit.
    function proformaSummary(kind, amount, paid) {
        const applied = kind === 'Full' ? paid : 0;
        const net = basis(amount);
        return { net, vat: amount - net, applied, requested: amount - applied };
    }
    if (typeof module !== 'undefined' && module.exports) module.exports = { cents, calculate, basis, proformaSummary };
    if (typeof document === 'undefined') return;

    const get = selector => document.querySelector(selector);
    get('[data-standalone-print]')?.addEventListener('click', () => window.print());
    const confirmation = get('[data-standalone-confirm]');
    if (confirmation) {
        const check = confirmation.elements.confirmed, submit = confirmation.querySelector('button[type=submit]');
        check.addEventListener('change', () => { submit.disabled = !check.checked; });
        window.addEventListener('pageshow', () => { check.checked = false; submit.disabled = true; });
        confirmation.addEventListener('submit', () => { submit.disabled = true; });
    }
    const store = get('[data-handover-store]');
    store?.addEventListener('change', () => {
        if (confirmation) confirmation.hidden = true;
        store.form.requestSubmit();
    });

    const cancellation = get('[data-cancellation-picker]');
    const editor = cancellation || get('[data-standalone-editor]');
    if (!editor) return;
    get('[data-standalone-edit]')?.addEventListener('click', () => {
        get('[data-sale-preview]').remove();
        editor.hidden = false;
        const source = get('[data-proforma-source]');
        if (source) source.hidden = false;
        window.scrollTo(0, 0);
    });

    const element = (tag, cls = '', text) => {
        const node = document.createElement(tag);
        node.className = cls;
        if (text != null) node.textContent = text;
        return node;
    };
    const euro = new Intl.NumberFormat('bg-BG', { style: 'currency', currency: 'EUR' });
    const money = n => euro.format(n / 100);
    const rows = [], list = get('[data-invoice-lines]'), errors = get('[data-standalone-error]');
    const buyer = get('[data-customer-query]'), products = get('[data-product-query]');
    const recipient = editor.elements[cancellation ? 'Input.RecipientN' : 'RecipientN'], selected = get('[data-selected-customer]');

    const proforma = get('[data-proforma]'), order = get('[data-proforma-order]');

    function refresh() {
        // Cancellations reuse only the recipient selection, not the invoice line editor.
        if (cancellation) {
            recipient.dispatchEvent(new Event('change', { bubbles: true }));
            return;
        }
        let error = order ? refreshOrder() : refreshLines();
        const ready = order || rows.length;
        if (buyer && (buyer.value || ready) && !recipient.value) error ||= 'Изберете получател от „Контрагенти“.';
        if (ready && !editor.elements.MethodN.value) error ||= 'Изберете начин на плащане.';
        if (proforma && !editor.elements.DueOn.validity.valid) error ||= 'Проверете срока на валидност на проформата.';
        errors.textContent = error;
        editor.querySelector('[type=submit]').disabled = !!error || !recipient.value || !ready;
    }

    function refreshOrder() {
        const selectedKind = order.querySelector('input:checked:not(:disabled)');
        const kind = selectedKind?.value;
        const summary = proformaSummary(kind, Number(selectedKind?.dataset.amount ?? 0), Number(order.dataset.paid));
        get('[data-net]').textContent = money(summary.net);
        get('[data-vat]').textContent = money(summary.vat);
        get('[data-total]').textContent = money(summary.requested);
        if (get('[data-proforma-paid]')) {
            get('[data-proforma-paid]').hidden = !summary.applied;
            get('[data-proforma-gross]').hidden = !summary.applied;
        }
        const note = get('[data-proforma-explanation]');
        if (kind === 'Full') {
            note.textContent = 'Всички стоки и услуги се показват поотделно. Платеното се приспада от сумата за превод.';
        } else {
            const title = kind === 'Deposit' ? 'Капаро' : 'Остатък';
            note.textContent = kind ? 'На проформата ще има един ред „' + title + ' по поръчка №' + order.dataset.proformaOrder + '“.' : '';
        }
        if (+order.dataset.balance <= 0) return 'Поръчката е платена изцяло. Няма сума за плащане.';
        return summary.requested > 0 ? '' : 'Изберете сума на проформата.';
    }

    function refreshLines() {
        let total = 0, error = '';
        rows.forEach((row, i) => {
            for (const [name, field] of Object.entries(row.fields)) field.name = 'Lines[' + i + '].' + name;
            const f = row.fields;
            const sum = calculate(f.UnitPrice.value, f.Discount.value, f.Quantity.value);
            row.amount.textContent = sum ? money(sum.total) : '—';
            row.discounted.textContent = sum && +cents(f.Discount.value) > 0
                ? 'След отстъпка · ' + money(sum.unit) + ' за бр.' : '';
            if (!error) {
                if (row.missing) error = 'Премахнете недостъпния артикул и изберете нов от каталога.';
                else if (f.Name && !f.Name.value.trim()) error = 'Въведете описание на услугата.';
                else if (!sum || !row.service && !sum.unit) error = 'Проверете ред ' + (i + 1) + '. Въведете брой, цена и отстъпка с до два десетични знака.';
            }
            total += sum?.total || 0;
        });
        if (!error && rows.length && (!total || total > 99999999900)) error = 'Проверете общата стойност на документа.';
        const net = basis(total);
        get('[data-net]').textContent = money(net);
        get('[data-vat]').textContent = money(total - net);
        get('[data-total]').textContent = money(total);
        get('[data-standalone-empty]').hidden = rows.length > 0;
        if (!proforma) {
            get('[data-standalone-hint]').textContent = rows.some(r => !r.service)
                ? 'При издаване няма движение в склада. Всички стоки се предават наведнъж с една стокова разписка.'
                : 'Получените суми се записват отделно в „Плащания“ по номера на фактурата.';
        }
        get('[data-custom-service]').disabled = rows.length >= 100;
        products.disabled = rows.length >= 100;
        return error;
    }

    function add(product, line, focus = true) {
        if (rows.length >= 100) return;
        const custom = !product && !line?.productN;
        const missing = !product && !custom;
        const service = custom || product?.isService;
        const section = element('div', 'standalone-row');
        const fields = {}, prices = element('div', 'standalone-fields');
        const field = (parent, name, label, value, type, max) => {
            const node = element('input', 'form-control');
            fields[name] = node;
            node.value = value ?? '';
            if (!label) {
                node.type = 'hidden';
                parent.append(node);
            } else {
                const container = element('label', 'sale-field', label);
                node.required = true;
                node.inputMode = type;
                node.maxLength = max;
                container.append(node);
                parent.append(container);
            }
            return node;
        };
        const head = element('div', 'aw-head');
        const title = element('div', '', product?.name || (custom ? 'Услуга със свободно описание' : 'Недостъпен артикул'));
        title.append(element('small', '', [product?.sku, service ? 'Услуга' : 'Стока'].filter(Boolean).join(' · ')));
        const remove = element('button', 'wh-text', 'Премахни');
        remove.type = 'button';
        remove.setAttribute('aria-label', 'Премахни · ' + title.firstChild.textContent);
        head.append(title, remove);
        section.append(head);
        if (custom) field(section, 'Name', 'Описание на услугата *', line?.name, 'text', 150);
        else {
            field(section, 'ProductN', null, product?.productN ?? line?.productN);
            field(section, 'VariantN', null, product?.variantN ?? line?.variantN);
        }
        field(prices, 'Quantity', 'Брой', line?.quantity ?? 1, 'numeric', 4);
        const price = line ? line.unitPrice : product?.price;
        field(prices, 'UnitPrice', 'Цена с ДДС, €', String(price ?? '').replace('.', ','), 'decimal', 9);
        field(prices, 'Discount', 'Отстъпка, %', String(line?.discount ?? 0).replace('.', ','), 'decimal', 6);
        const amount = element('strong'), discounted = element('small');
        prices.append(amount);
        section.append(prices, discounted);
        list.append(section);
        const row = { fields, amount, discounted, missing, service };
        rows.push(row);
        remove.addEventListener('click', () => {
            rows.splice(rows.indexOf(row), 1);
            section.remove();
            refresh();
        });
        if (focus) {
            refresh();
            const target = fields.Name || fields.Quantity;
            target.focus();
            target.select();
        }
    }

    function picker(input, format, choose) {
        const box = document.getElementById(input.getAttribute('aria-controls'));
        // Let in-flight database lookups finish. Ignore superseded results even during debounce.
        let timer, revision = 0;
        function close() {
            revision++;
            clearTimeout(timer);
            box.hidden = true;
            box.replaceChildren();
        }
        function search() {
            close();
            const term = input.value.trim();
            if (input === buyer && (!term || recipient.value)) return;
            const current = revision;
            const isCurrent = () => revision === current && input.value.trim() === term;
            timer = setTimeout(async () => {
                if (!isCurrent()) return;
                try {
                    const url = new URL(input.dataset.url, location.href);
                    url.searchParams.set('q', term);
                    const reply = await fetch(url, { cache: 'no-store' });
                    if (!reply.ok) throw new Error();
                    const matches = await reply.json();
                    if (!isCurrent()) return;
                    for (const match of matches) {
                        const button = element('button', '', format(match));
                        button.type = 'button';
                        button.addEventListener('click', () => { close(); choose(match); });
                        box.append(button);
                    }
                    if (!matches.length) box.append(element('div', 'p-2', 'Няма съвпадения.'));
                } catch {
                    if (!isCurrent()) return;
                    box.append(element('div', 'p-2', 'Търсенето не успя. Опитайте отново.'));
                }
                box.hidden = false;
            }, 180);
        }
        input.addEventListener('input', search);
        input.addEventListener('focus', search);
        input.addEventListener('keydown', e => {
            if (e.key === 'Escape') close();
            if (e.key === 'Enter' || e.key === 'ArrowDown') {
                e.preventDefault();
                box.querySelector('button')?.focus();
            }
        });
        document.addEventListener('click', e => { if (!input.parentElement.parentElement.contains(e.target)) close(); });
        return close;
    }
    async function selectBuyer(match) {
        recipient.value = match.n;
        buyer.value = match.name;
        selected.replaceChildren();
        refresh();
        // Keep the selected site in the picker and show its billing party just as on the invoice.
        const url = new URL(selected.dataset.url, location.href);
        url.searchParams.set('n', match.n);
        try {
            const response = await fetch(url, { cache: 'no-store', redirect: 'error' });
            if (!response.ok) throw new Error();
            const party = await response.text();
            if (recipient.value === String(match.n)) selected.innerHTML = party;
        } catch {
            if (recipient.value === String(match.n)) selected.textContent = 'Проверете данните на получателя в прегледа.';
        }
    }
    if (buyer) {
        buyer.addEventListener('input', () => { recipient.value = ''; selected.replaceChildren(); });
        const closeBuyer = picker(buyer, match => match.name, selectBuyer);
        get('[data-sale-new]')?.addEventListener('sale-recipient-created', e => { closeBuyer(); selectBuyer(e.detail); });
    }
    if (cancellation) return;
    if (products) {
        picker(products, p => [p.name, p.sku, p.isService ? 'Услуга' : '', money(cents(p.price))].filter(Boolean).join(' · '),
            product => { products.value = ''; add(product); });
        get('[data-custom-service]').addEventListener('click', () => add(null));
        for (const line of JSON.parse(list.dataset.initial)) add(line.product, line, false);
    }
    editor.addEventListener('input', refresh);
    editor.addEventListener('change', refresh);
    refresh();
})();
