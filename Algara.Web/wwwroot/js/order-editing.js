(function (root, factory) {
    const api = factory();
    if (typeof module === 'object' && module.exports) module.exports = api;
    if (root.document) {
        root.AlgaraOrderAmounts = { cents: api.cents, total: api.total, split: api.split };
        const init = (scope, signal) => scope.querySelectorAll('[data-order-editor]').forEach(form => api.attach(form, signal));
        init(root.document);
        root.document.addEventListener('admin:editor', e => init(e.detail.root, e.detail.signal));
    }
})(typeof globalThis !== 'undefined' ? globalThis : this, function () {
    'use strict';
    function cents(raw) {
        const value = String(raw == null ? '' : raw).trim().replace(',', '.');
        if (!/^\d+(?:\.\d{1,2})?$/.test(value)) return null;
        const pieces = value.split('.');
        const amount = Number(pieces[0]) * 100 + Number(((pieces[1] || '') + '00').slice(0, 2));
        return Number.isSafeInteger(amount) && amount <= 99999999900 ? amount : null;
    }
    function total(lines, delivery) {
        let amount = cents(delivery);
        if (amount == null) return null;
        for (const row of lines) {
            const price = cents(row.price), quantity = Number(row.quantity);
            if (price == null || (!row.service && !price) || !Number.isInteger(quantity) || quantity < 1 || quantity > 99 || row.service && quantity !== 1) return null;
            amount += price * quantity;
            if (!Number.isSafeInteger(amount)) return null;
        }
        return amount;
    }
    // Both subtotals exclude delivery until the two independent quotes are available.
    function split(goods, services, payment) {
        let separated = 0, remaining = 0, moved = 0, retained = 0;
        for (const row of goods) {
            const price = cents(row.price), units = Number(row.units);
            if (price == null || String(row.units).trim() === '' || !Number.isInteger(units) ||
                units < 0 || units > row.ready || units > row.ordered) return { error: 'quantity' };
            separated += price * units;
            remaining += price * (row.ordered - units);
            moved += units;
            retained += row.ordered - units;
        }
        if (!moved || !retained) return { error: 'empty' };
        for (const row of services) {
            const amount = cents(row.amount), price = cents(row.price);
            if (price == null || amount == null || amount > price) return { error: 'service' };
            separated += amount;
            remaining += price - amount;
        }
        const result = { separated, remaining };
        if (payment) {
            const paid = cents(payment.paid), amount = cents(payment.amount);
            if (paid == null || amount == null || amount > paid) return { error: 'payment' };
            result.separatedPaid = amount;
            result.remainingPaid = paid - amount;
        }
        return result;
    }
    function attach(form, signal) {
        const doc = form.ownerDocument, rows = form.querySelector('[data-lines]');
        if (!rows) return;
        const data = form.dataset, search = form.querySelector('[data-product-search]'), results = form.querySelector('[data-product-results]');
        const searchError = form.querySelector('[data-search-error]'), draftTotal = form.querySelector('[data-draft-total]');
        const previewToken = form.querySelector('[name="PreviewToken"]');
        const currency = new Intl.NumberFormat(doc.documentElement.lang || 'bg', { style: 'currency', currency: 'EUR' });
        let timer, request, sequence = 0;
        signal?.addEventListener('abort', () => { clearTimeout(timer); request?.abort(); });
        function fields(row) { return Object.fromEntries(Array.from(row.querySelectorAll('[data-field]')).map(el => [el.dataset.field, el])); }
        function reindex() {
            rows.querySelectorAll('[data-line]').forEach((row, index) => {
                row.querySelectorAll('[data-field]').forEach(el => {
                    const old = el.id, key = el.dataset.field;
                    el.name = 'Lines[' + index + '].' + key;
                    el.id = 'Lines_' + index + '__' + key;
                    row.querySelectorAll('label').forEach(label => { if (label.htmlFor === old) label.htmlFor = el.id; });
                });
                row.querySelectorAll('[data-error]').forEach(el => el.setAttribute('data-valmsg-for', 'Lines[' + index + '].' + el.dataset.error));
                row.querySelector('[data-remove]').value = 'remove:' + index;
            });
        }
        function refresh() {
            const values = [];
            rows.querySelectorAll('[data-line]').forEach(row => {
                const f = fields(row), value = { price: f.UnitPrice.value, quantity: f.Quantity.value, service: row.dataset.service === 'true' };
                values.push(value);
                const sum = total([value], '0');
                row.querySelector('[data-line-total]').textContent = sum == null ? '—' : currency.format(sum / 100);
            });
            const items = total(values, '0');
            form.querySelector('[data-items-total]').textContent = items == null ? '—' : currency.format(items / 100);
            const amount = total(values, form.querySelector('[name="DeliveryAmount"]').value);
            draftTotal.textContent = amount == null ? '—' : currency.format(amount / 100);
        }
        function invalidate() {
            const hadPreview = Boolean(previewToken && previewToken.value);
            if (previewToken) previewToken.value = '';
            const agreement = form.querySelector('[name="CustomerAgreed"][type="checkbox"]');
            if (agreement) agreement.checked = false;
            const submit = form.querySelector('[data-submit]');
            if (submit) submit.disabled = true;
            if (hadPreview || submit) form.querySelector('[data-preview-stale]').hidden = false;
            refresh();
        }
        function element(tag, text, className) {
            const el = doc.createElement(tag);
            if (text != null) el.textContent = text;
            if (className) el.className = className;
            return el;
        }
        function add(rowData) {
            const count = rows.querySelectorAll('[data-line][data-service="' + (rowData.isService ? 'true' : 'false') + '"]').length;
            if (count >= (rowData.isService ? 20 : 30)) {
                form.querySelector('[data-lines-error]').textContent = data.lineLimit;
                return;
            }
            const row = element('article', null, 'order-edit-line' + (rowData.isService ? ' order-edit-service' : ''));
            row.dataset.line = ''; row.dataset.service = rowData.isService ? 'true' : 'false';
            function input(key, value, type, labelText, host) {
                const el = element(type === 'textarea' ? 'textarea' : 'input');
                el.dataset.field = key; el.id = 'new_' + key; el.value = value == null ? '' : value;
                if (type !== 'textarea') el.type = type;
                if (type !== 'hidden') {
                    el.className = 'form-control';
                    const label = element('label', labelText, 'form-label'); label.htmlFor = el.id;
                    host.append(label);
                }
                host.append(el);
                return el;
            }
            input('ItemN', '', 'hidden', '', row);
            input('ProductN', rowData.productN, 'hidden', '', row);
            input('VariantN', rowData.variantN, 'hidden', '', row);
            input('IsService', rowData.isService ? 'true' : 'false', 'hidden', '', row);
            input('ServiceRole', rowData.serviceRole || '', 'hidden', '', row);
            const nameHost = element('div', null, 'order-edit-name');
            if (rowData.isService) input('Name', rowData.name, 'text', data.nameLabel, nameHost).maxLength = 100;
            else {
                nameHost.append(element('strong', rowData.name), element('div', rowData.variantLabel || '', 'small text-muted'));
                input('Name', rowData.name, 'hidden', '', nameHost);
                const custom = element('input', null, 'form-check-input');
                custom.type = 'checkbox'; custom.value = 'true'; custom.dataset.field = 'IndividualManufacture';
                custom.id = 'new_IndividualManufacture'; custom.dataset.manufacture = '';
                custom.checked = custom.disabled = !!rowData.individualManufacture;
                const label = element('label', null, 'oe-check oe-manufacture');
                label.htmlFor = custom.id; label.append(custom, data.customLabel);
                const stock = element('div', null, 'oe-hint');
                stock.dataset.lineStock = ''; stock.dataset.available = rowData.available ?? '';
                stock.dataset.backorder = String(!!rowData.allowsBackorder);
                nameHost.append(label, stock);
            }
            const remove = element('button', '×', 'oe-remove');
            remove.title = data.removeLabel;
            remove.setAttribute('aria-label', data.removeLabel + ' ' + rowData.name);
            remove.type = 'submit'; remove.name = 'command'; remove.dataset.remove = ''; remove.formNoValidate = true;
            const quantityHost = element('div'), priceHost = element('div');
            const quantity = input('Quantity', '1', 'number', data.quantityLabel, quantityHost);
            quantity.min = '1'; quantity.max = rowData.isService ? '1' : '99'; quantity.readOnly = !!rowData.isService;
            const price = input('UnitPrice', rowData.unitPrice, 'text', data.priceLabel + ' (€)', priceHost);
            price.inputMode = 'decimal'; price.maxLength = 30;
            price.required = quantity.required = true;
            const lineTotal = element('strong', null, 'oe-price'); lineTotal.dataset.lineTotal = '';
            row.append(nameHost, quantityHost, priceHost, lineTotal, remove);
            if (rowData.isService) input('Comment', '', 'hidden', '', row);
            else {
                const note = element('div', null, 'oe-wide');
                const comment = input('Comment', '', 'textarea', data.commentLabel, note);
                comment.maxLength = 6000; comment.rows = 1; comment.required = !!rowData.individualManufacture;
                row.append(note);
            }
            rows.append(row); reindex(); invalidate();
            (rowData.isService ? fields(row).Name : fields(row).Quantity).focus();
        }
        form.addEventListener('input', event => {
            if (event.target === search || event.target.name === 'CustomerAgreed') return;
            invalidate();
        });
        form.addEventListener('click', event => {
            const remove = event.target.closest('[data-remove]');
            if (remove) { event.preventDefault(); remove.closest('[data-line]').remove(); reindex(); invalidate(); return; }
            const service = event.target.closest('[data-add-service]');
            if (service) {
                event.preventDefault();
                add({ isService: true, serviceRole: service.dataset.serviceRole, productN: service.dataset.productN,
                    name: service.dataset.productName, unitPrice: service.dataset.price });
            }
        });
        function showResults(show) {
            results.hidden = !show;
            search.setAttribute('aria-expanded', String(show));
        }
        async function find() {
            const query = search.value.trim(), token = ++sequence;
            if (request) request.abort();
            results.replaceChildren(); showResults(false); searchError.textContent = '';
            if (query.length < 2) return;
            request = new AbortController();
            try {
                const url = new URL(data.searchUrl, doc.baseURI); url.searchParams.set('q', query);
                const response = await fetch(url, { credentials: 'same-origin', headers: { Accept: 'application/json' }, signal: request.signal, cache: 'no-store' });
                if (!response.ok) throw new Error('search');
                const items = await response.json();
                if (token !== sequence || query !== search.value.trim()) return;
                if (!items.length) results.append(element('p', data.noResults, 'small m-2'));
                items.forEach(item => {
                    const row = element('div', null, 'oe-result');
                    const button = element('button', data.addLabel, 'btn btn-sm btn-outline-primary');
                    const details = element('div', [item.name, item.variantLabel, currency.format(Number(item.unitPrice))].filter(Boolean).join(' — '));
                    const available = item.individualManufacture ? data.customLabel : data.stockLabel + ': ' + (item.available ?? data.stockUnknown);
                    details.append(element('div', available, 'small text-muted'));
                    button.type = 'button';
                    button.addEventListener('click', () => { add(item); showResults(false); });
                    row.addEventListener('click', event => { if (!button.contains(event.target)) button.click(); });
                    row.append(button, details); results.append(row);
                });
                showResults(doc.activeElement === search);
            } catch (error) {
                if (error.name !== 'AbortError' && token === sequence) searchError.textContent = data.searchError;
            }
        }
        if (search) {
            search.addEventListener('input', () => {
                clearTimeout(timer); ++sequence; request?.abort();
                results.replaceChildren(); showResults(false); searchError.textContent = '';
                timer = setTimeout(find, 300);
            });
            search.addEventListener('focus', () => { if (results.childElementCount) showResults(true); });
            search.addEventListener('keydown', event => {
                if (event.key === 'Escape' && !results.hidden) { event.preventDefault(); showResults(false); }
                if (event.key === 'ArrowDown' && !results.hidden) { event.preventDefault(); results.querySelector('button')?.focus(); }
            });
            results.addEventListener('keydown', event => {
                if (event.key === 'Escape') { event.preventDefault(); search.focus(); showResults(false); }
                if (event.key === 'ArrowDown' || event.key === 'ArrowUp') {
                    event.preventDefault();
                    const buttons = Array.from(results.querySelectorAll('button'));
                    const index = buttons.indexOf(event.target) + (event.key === 'ArrowDown' ? 1 : -1);
                    buttons[(index + buttons.length) % buttons.length]?.focus();
                }
            });
            doc.addEventListener('click', event => { if (!event.target.closest('.order-editor-search')) showResults(false); }, { signal });
        }
        reindex(); refresh();
        const firstError = Array.from(form.querySelectorAll('.field-validation-error')).find(el => el.textContent.trim());
        if (firstError) {
            const name = firstError.getAttribute('data-valmsg-for');
            const control = Array.from(form.elements).find(el => el.name === name && el.type !== 'hidden' && !el.disabled);
            if (control) control.focus();
            else { firstError.tabIndex = -1; firstError.focus(); }
        }

    }
    return { cents, total, split, attach };
});
