(() => {
    'use strict';

    // Match SaleRules and DocumentItem. Discounts are in hundredths of a percent,
    // rounded on the unit price before multiplying by the quantity.
    function cents(value) {
        const parts = /^(\d{1,12})(?:[.,](\d{1,2}))?$/.exec(String(value).trim());
        return parts ? Number(parts[1]) * 100 + Number((parts[2] ?? '').padEnd(2, '0')) : null;
    }

    function lineAmount(price, discount, count) {
        const unit = cents(price), rate = cents(discount);
        if (unit == null || unit > 119999999 || rate == null || rate > 10000 ||
            !Number.isInteger(count) || count < 1 || count > 9999) return null;
        const each = Math.round(unit * (10000 - rate) / 10000);
        return { each, total: each * count };
    }

    function returnAmount(total, remaining, count) {
        if (total == null || !Number.isInteger(count) || count < 1 || count > remaining || count > 9999) return null;
        return Number((BigInt(total) * BigInt(count) + BigInt(Math.floor(remaining / 2))) / BigInt(remaining));
    }

    function limits(product) {
        return product.isService ? 1 : Math.min(9999, Math.max(0, product.available ?? 9999));
    }

    function paymentTerms(mode, total, amount) {
        const paid = mode === 'full' ? total : mode === 'none' ? 0 : cents(amount);
        return {
            method: mode !== 'none', partial: mode === 'partial', due: mode !== 'full',
            balance: total == null || paid == null || paid > total ? null : total - paid
        };
    }

    if (typeof module !== 'undefined' && module.exports) {
        module.exports = { cents, lineAmount, returnAmount, limits, paymentTerms };
        return;
    }

    document.querySelector('[data-print-sale]')?.addEventListener('click', () => window.print());
    document.querySelector('[data-print-both]')?.addEventListener('click', () => {
        document.body.classList.add('print-pair');
        try { window.print(); }
        finally { document.body.classList.remove('print-pair'); }
    });
    const papers = document.querySelectorAll('[data-paper]');
    for (const button of papers) {
        button.addEventListener('click', () => {
            for (const tab of papers) {
                tab.setAttribute('aria-pressed', String(tab === button));
                document.getElementById(tab.dataset.paper).hidden = tab !== button;
            }
        });
    }
    document.querySelector('#invoice-method')?.addEventListener('change', event => {
        // Changing the payment label needs a new, server-reviewed invoice ticket.
        const issue = document.querySelector('.invoice-confirm button[type="submit"]');
        if (issue) issue.disabled = true;
        event.target.form.requestSubmit();
    });
    const form = document.querySelector('[data-sale-editor]');
    if (!form) return;
    const find = selector => form.querySelector(selector);
    const field = name => form.elements.namedItem(name);
    const money = n => n == null ? '—' : (n / 100).toLocaleString('bg-BG', {
        minimumFractionDigits: 2, maximumFractionDigits: 2
    }) + ' €';
    const review = find('[data-sale-review]');
    function show(input, display) {
        input.closest('label').hidden = !display;
        input.disabled = !display;
    }

    function credit() {
        const source = field('SourceDocumentItemN'), mode = field('ValueOnly');
        const quantity = field('Quantity'), amount = field('CreditAmount');
        const paired = field('IssueCreditNote');
        const invoiceLimit = paired?.type === 'hidden' ? cents(paired.dataset.limit) : null;
        function update() {
            const option = source.selectedOptions[0];
            review.disabled = !option;
            if (!option) {
                find('[data-credit-effect]').textContent = 'Няма оставащи редове за корекция.';
                return;
            }
            const stock = option.dataset.service !== 'true', total = cents(option.dataset.total);
            const left = Number(option.dataset.count);
            mode.options[0].disabled = !stock;
            mode.options[1].disabled = total === 0;
            if (!stock) mode.value = 'true';
            if (!total) mode.value = 'false';
            const valueOnly = mode.value === 'true';
            show(quantity, !valueOnly);
            show(amount, valueOnly);
            quantity.max = Math.min(9999, left);
            const limit = Math.min(total, invoiceLimit ?? total);
            amount.max = limit / 100;
            const reduction = valueOnly ? cents(amount.value) : returnAmount(total, left, quantity.valueAsNumber);
            if (invoiceLimit != null) {
                review.disabled = !reduction || reduction > limit;
            } else if (paired) {
                paired.disabled = paired.dataset.invoiced !== 'true' || total === 0 || reduction === 0;
                if (paired.disabled) paired.checked = false;
                review.textContent = paired.checked ? 'Преглед на двата документа' : 'Преглед на разписката';
            }
            find('[data-credit-total]').textContent = money(reduction > total ? null : reduction);
            find('[data-credit-effect]').textContent = invoiceLimit != null && reduction > invoiceLimit
                ? 'Намалението надвишава остатъка по фактурата от ' + money(invoiceLimit) + '. Проверете приспаднатите аванси и другите корекции.'
                : valueOnly
                ? 'Без промяна на наличностите. Максимално намаление ' + money(limit) + '.'
                : 'Върнатите бройки постъпват в склада по първоначалната им складова стойност. Връщането на пари е отделна операция.';
        }
        source.addEventListener('change', () => {
            quantity.value = '1';
            amount.value = '';
            mode.value = 'false';
            update();
        });
        mode.addEventListener('change', update);
        paired?.addEventListener('change', update);
        quantity.addEventListener('input', update);
        amount.addEventListener('input', update);
        update();
    }

    // Invalidate pending results immediately on every change, including during debounce.
    function lookup(output, display) {
        let revision = 0, timer;
        return (params, waiting) => {
            clearTimeout(timer);
            const request = ++revision;
            output.hidden = params == null && !waiting;
            output.textContent = waiting || '';
            if (params == null) return;
            timer = setTimeout(async () => {
                try {
                    const url = new URL(output.dataset.url, location.href);
                    url.search = new URLSearchParams(params);
                    const response = await fetch(url, { headers: { Accept: 'application/json' }, cache: 'no-store' });
                    if (!response.ok || response.redirected) throw new Error();
                    const data = await response.json();
                    if (request === revision) display(data);
                } catch {
                    if (request === revision) output.textContent = 'Неуспешно зареждане. Опитайте отново.';
                }
            }, 220);
        };
    }

    function direct() {
        const store = field('StoreN'), search = find('[data-sale-search]'), catalog = find('[data-sale-catalog]');
        const list = find('[data-sale-lines]'), draft = JSON.parse(list.dataset.draft);
        const lines = new Map(), products = new Map();
        const key = p => p.productN + '/' + (p.variantN ?? '-');
        const payment = field('Payment'), amount = field('Amount');
        const method = field('MethodN'), expected = field('PayType');
        // Only a fresh suggestion follows the receipt. Keep explicit choices and restored drafts.
        let followMethod = expected.dataset.followMethod === 'true';
        function suggestMethod() {
            if (followMethod) expected.value = payment.value === 'none' ? '' : method.value;
        }
        const buyer = find('[data-sale-buyer]'), customers = find('[data-sale-customers]');
        const partner = field('PartnerN'), retail = find('[data-sale-retail]');
        const template = document.getElementById('sale-line').content;
        function update() {
            let total = 0, valid = true;
            for (const row of lines.values()) {
                const value = lineAmount(row.price.value, row.discount.value, row.quantity.valueAsNumber);
                row.subtotal.textContent = money(value?.total);
                row.unit.textContent = value && row.discount.valueAsNumber ? 'След отстъпка · ' + money(value.each) + ' за брой' : '';
                if (!value) valid = false;
                else total += value.total;
            }
            for (const [id, item] of products) {
                const selected = lines.get(id)?.quantity.valueAsNumber || 0;
                const free = limits(item.product) - selected;
                item.button.disabled = free <= 0 || (!selected && lines.size >= 100);
                item.hint.textContent = item.product.isService ? (selected ? 'В разписката' : 'Услуга')
                    : free > 0 ? 'Свободни · ' + free + ' бр.' : selected ? 'В разписката · ' + selected + ' бр.' : 'Няма свободни бройки';
            }
            find('[data-sale-empty]').hidden = lines.size > 0;
            find('[data-sale-total]').textContent = money(valid ? total : null);
            review.disabled = !lines.size;
            const terms = paymentTerms(payment.value, valid ? total : null, amount.value);
            show(method, terms.method);
            show(amount, terms.partial);
            show(field('DueOn'), terms.due);
            amount.max = Math.max(0, total - 1) / 100;
            find('[data-sale-remainder]').textContent = terms.due ? 'За доплащане · ' + money(terms.balance) : '';
            buyer.required = terms.due;
            retail.hidden = terms.due || !buyer.value;
            buyer.placeholder = terms.due ? 'Име или код на клиент' : 'Клиент на дребно';
            buyer.setCustomValidity(!partner.value && buyer.value ? 'Изберете клиент от резултатите.' : '');
            find('#sale-buyer-hint').textContent = terms.due
                ? 'При неплатен остатък изберете конкретен клиент от резултатите.'
                : 'Оставете празно за клиент на дребно или потърсете по име или код.';
        }
        function nameFields() {
            let index = 0;
            for (const row of lines.values()) {
                for (const input of row.root.querySelectorAll('[data-field]'))
                    input.name = 'Lines[' + index + '].' + input.dataset.field;
                index++;
            }
        }
        function add(product, line) {
            const id = key(product);
            if (lines.has(id)) {
                const { quantity } = lines.get(id);
                if (quantity.valueAsNumber < limits(product)) quantity.stepUp();
                return;
            }
            if (lines.size >= 100) return;
            const root = template.cloneNode(true).firstElementChild;
            const fill = (name, value) => {
                const input = root.querySelector('[data-field="' + name + '"]');
                input.value = value ?? '';
                return input;
            };
            const quantity = fill('Quantity', line?.quantity ?? 1);
            quantity.max = limits(product);
            quantity.readOnly = !!product.isService;
            const price = fill('UnitPrice', line?.unitPrice ?? product.price);
            if (product.isService) price.min = 0;
            const discount = fill('Discount', line?.discount ?? 0);
            fill('ProductN', product.productN);
            fill('VariantN', product.variantN);
            root.querySelector('[data-name]').textContent = product.name;
            root.querySelector('[data-code]').textContent = product.sku;
            const remove = root.querySelector('[data-remove]');
            remove.setAttribute('aria-label', 'Премахни ' + product.name);
            remove.addEventListener('click', () => {
                lines.delete(id);
                root.remove();
                nameFields();
                update();
                search.focus();
            });
            lines.set(id, { root, quantity, price, discount,
                subtotal: root.querySelector('[data-subtotal]'), unit: root.querySelector('[data-unit]') });
            list.append(root);
        }
        const loadCatalog = lookup(catalog, data => {
            catalog.replaceChildren();
            if (!data.length) catalog.textContent = 'Няма намерени артикули.';
            for (const product of data) {
                const id = key(product);
                const button = document.createElement('button'), title = document.createElement('strong');
                const hint = document.createElement('small'), price = document.createElement('b');
                title.textContent = [product.sku, product.name].filter(Boolean).join(' · ');
                price.textContent = money(cents(product.price));
                button.type = 'button';
                button.setAttribute('aria-label', 'Добави ' + title.textContent);
                button.append(title, price, hint);
                catalog.append(button);
                products.set(id, { product, button, hint });
                if (lines.has(id)) lines.get(id).quantity.max = limits(product);
                button.addEventListener('click', () => { add(product); nameFields(); update(); });
            }
            update();
        });
        function refresh() {
            products.clear();
            loadCatalog(store.value ? { storeN: store.value, q: search.value.trim() } : null,
                store.value ? 'Зареждане…' : 'Изберете склад за търсене.');
        }
        const loadBuyers = lookup(customers, data => {
            customers.replaceChildren();
            if (!data.length) customers.textContent = 'Няма намерени клиенти.';
            for (const option of data) {
                const button = document.createElement('button');
                button.type = 'button';
                button.textContent = option.name;
                button.addEventListener('click', () => choose(option));
                customers.append(button);
            }
        });
        function choose(option) {
            partner.value = option?.n ?? '';
            buyer.value = option?.name ?? '';
            loadBuyers(null);
            update();
            buyer.focus();
        }
        buyer.addEventListener('input', () => {
            partner.value = '';
            loadBuyers(buyer.value.trim() ? { q: buyer.value.trim() } : null, buyer.value.trim() ? 'Търсене…' : '');
            update();
        });
        buyer.addEventListener('keydown', e => { if (e.key === 'Escape') loadBuyers(null); });
        retail.addEventListener('click', () => choose(null));
        list.addEventListener('input', update);
        expected.addEventListener('change', () => { followMethod = false; });
        method.addEventListener('change', suggestMethod);
        payment.addEventListener('change', () => { suggestMethod(); update(); });
        amount.addEventListener('input', update);
        search.addEventListener('input', refresh);
        store.addEventListener('change', () => {
            // A previous store's free quantities do not apply. Recheck all lines on preview.
            for (const row of lines.values()) if (!row.quantity.readOnly) row.quantity.max = 9999;
            refresh();
        });
        const saved = new Map(draft.products.map(p => [key(p), p]));
        for (const line of draft.lines) {
            add(saved.get(key(line)) ?? { ...line, name: 'Недостъпен артикул №' + line.productN, available: 0 }, line);
        }
        nameFields();
        update();
        refresh();
    }

    function init() {
        if (field('SourceDocumentItemN')) credit();
        else if (find('[data-sale-lines]')) direct();
        else {
            const status = field('Status');
            const update = () => show(field('Waybill'), status.value === 'Shipped');
            status.addEventListener('change', update);
            update();
        }
    }
    if (!form.hidden) init();
    else document.querySelector('[data-sale-edit]').addEventListener('click', () => {
        document.querySelector('[data-sale-preview]').remove();
        form.hidden = false;
        init();
        document.getElementById('sale-title').focus();
    });
})();
