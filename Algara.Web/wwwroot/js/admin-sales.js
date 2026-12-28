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
        if (button.dataset.paper === 'single-report' && window.location.hash === '#single-report') button.click();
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

    function buyerPicker(owner, onChoose, onTyping) {
        const get = selector => owner.querySelector(selector);
        const buyer = get('[data-sale-buyer]');
        if (!buyer) return;
        const customers = get('[data-sale-customers]');
        const options = get('[data-sale-options]'), retail = get('[data-sale-retail-option]');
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
        function close() {
            loadBuyers(null);
            if (options) options.hidden = true;
        }
        function choose(option) {
            buyer.value = option?.name ?? '';
            onChoose(option);
            if (!owner.hidden && owner.isConnected !== false) buyer.focus();
            close();
        }
        if (options) {
            const picker = buyer.closest('.wh-picker');
            const open = () => { if (!retail.hidden) options.hidden = false; };
            buyer.addEventListener('focus', open);
            buyer.addEventListener('click', open);
            retail.addEventListener('click', () => choose(null));
            picker.addEventListener('focusout', event => {
                if (event.relatedTarget && !picker.contains(event.relatedTarget)) close();
            });
            document.addEventListener('pointerdown', event => {
                if (!options.hidden && !picker.contains(event.target)) close();
            });
        }
        buyer.addEventListener('input', () => {
            const q = buyer.value.trim();
            loadBuyers(q ? { q } : null, q ? 'Търсене…' : '');
            if (options) options.hidden = !q && retail.hidden;
            onTyping();
        });
        buyer.addEventListener('keydown', e => {
            if (e.key === 'Escape') close();
            if (e.key === 'Enter' && !(options || customers).hidden) e.preventDefault();
            if (e.key === 'ArrowDown' && options && !options.hidden) {
                e.preventDefault();
                options.querySelector('button:not([hidden])')?.focus();
            }
        });
        get('[data-sale-retail]').addEventListener('click', () => choose(null));
        const requested = get('[data-sale-requested]');
        requested?.addEventListener('click', () => choose(requested.dataset));
        get('[data-sale-new]')?.addEventListener('sale-recipient-created', event => choose(event.detail));
    }

    function advice(owner, paired, retail) {
        const button = owner.querySelector('[data-sale-requested]');
        const same = button && String(field('PartnerN').value) === button.dataset.n;
        if (button) button.hidden = !paired || same;
        const note = owner.querySelector('[data-sale-advice]');
        if (note) note.textContent = !paired ? 'Ще се издаде само стоковата разписка.'
            : retail ? 'За фактура изберете фирма. Сега е избран „Отчет продажба“.'
            : same ? 'Избраният получател съвпада със заявката.'
            : button && field('PartnerN').value ? 'Избраният получател е различен от заявения. Сверете данните.'
            : 'Сверете данните с избрания получател.';
    }

    function syncRecipient() {
        const buyer = find('[data-sale-buyer]'), payment = field('Payment');
        const required = !!payment && payment.value !== 'full';
        const selected = !!field('PartnerN')?.value;
        const retail = !!buyer && !required && !selected;
        const paired = !!field('IssueInvoice')?.checked;
        if (buyer) {
            buyer.required = required;
            const current = find('[data-sale-current]');
            if (current) current.hidden = !retail || !!buyer.value;
            const retailOption = find('[data-sale-retail-option]');
            if (retailOption) retailOption.hidden = required;
            buyer.setCustomValidity(!selected && buyer.value ? 'Изберете клиент от резултатите.' : '');
            find('[data-sale-retail]').hidden = required || !buyer.value;
            find('#sale-buyer-hint').textContent = required
                ? 'При неплатен остатък изберете конкретен клиент от резултатите.'
                : 'Потърсете контрагент или изберете „Клиент на дребно“.';
            const label = find('[data-sale-buyer-label]');
            if (label) label.textContent = paired ? 'Получател на двата документа' : 'Получател на разписката';
        }
        advice(form, paired, retail);
        if (!field('IssueInvoice')) return;
        find('[data-sale-pair-label]').textContent = retail ? 'Издай и „Отчет продажба“' : 'Издай и фактура';
        find('[data-sale-pair-hint]').textContent = retail ? 'За фактура изберете регистриран получател.'
            : paired ? 'Двата документа ще се издадат заедно.' : 'Можете да фактурирате разписката и по-късно.';
        find('[data-sale-report-hint]').hidden = !retail || !paired;
        const method = field('InvoiceMethodN'), expected = field('PayType');
        show(method, paired && !retail);
        method.options[0].textContent = expected.value
            ? 'От разписката · ' + expected.selectedOptions[0].textContent : 'От разписката';
        review.textContent = paired ? 'Преглед на двата документа' : 'Преглед на разписката';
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
        list.addEventListener('input', update);
        expected.addEventListener('change', () => { followMethod = false; syncRecipient(); });
        method.addEventListener('change', () => { suggestMethod(); syncRecipient(); });
        payment.addEventListener('change', () => { suggestMethod(); update(); syncRecipient(); });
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
        if (field('SourceDocumentItemN')) return credit();
        const setBuyer = option => {
            field('PartnerN').value = option?.n ?? '';
            syncRecipient();
        };
        buyerPicker(form, setBuyer, () => setBuyer(null));
        field('IssueInvoice')?.addEventListener('change', syncRecipient);
        if (find('[data-sale-lines]')) direct();
        else {
            const status = field('Status');
            const waybill = field('Waybill');
            if (waybill) {
                const update = () => show(waybill, status.value === 'Shipped');
                status.addEventListener('change', update);
                update();
            }
            field('PayType')?.addEventListener('change', syncRecipient);
        }
        syncRecipient();
    }

    function edit() {
        document.querySelector('[data-sale-preview]').remove();
        form.hidden = false;
        init();
        document.getElementById('sale-title').focus();
    }

    if (!form.hidden) return init();
    document.querySelector('[data-sale-edit]').addEventListener('click', edit);
    const confirmed = document.querySelector('[data-sale-confirm]');
    if (!confirmed) return;
    const preview = document.querySelector('[data-sale-preview]');
    const prerequisites = [...document.querySelectorAll('[data-sale-prerequisite]')];
    const submit = document.querySelector('[data-sale-issue]');
    let selecting = false;
    function validate() {
        confirmed.disabled = selecting || prerequisites.some(input => !input.checked);
        if (confirmed.disabled) confirmed.checked = false;
        submit.disabled = confirmed.disabled || !confirmed.checked;
    }
    for (const input of prerequisites) input.addEventListener('change', () => {
        confirmed.checked = false;
        validate();
    });
    confirmed.addEventListener('change', validate);
    confirmed.checked = false;
    validate();

    const buyer = preview.querySelector('[data-sale-buyer]');
    if (!buyer) return;
    const allowRetail = !field('Payment') || field('Payment').value === 'full';
    advice(preview, true, allowRetail && !field('PartnerN').value);
    const hint = preview.querySelector('#sale-preview-buyer-hint');
    hint.textContent = 'При смяна на получателя двата проекта се обновяват.';
    buyerPicker(preview, option => {
        // Never issue on the old ticket after a recipient or document type change.
        // Restoring the editor also restores the complete direct sale cart.
        field('PartnerN').value = option?.n ?? '';
        find('[data-sale-buyer]').value = option?.name ?? '';
        edit();
        form.requestSubmit();
    }, () => {
        selecting = true;
        validate();
        hint.textContent = 'Изберете получател от резултатите или се върнете с „Назад“.';
        preview.querySelector('[data-sale-retail]').hidden = !allowRetail;
    });
})();
