(function (root, factory) {
    const api = factory();
    if (typeof module === 'object' && module.exports) module.exports = api;
    if (root.document) root.document.querySelectorAll('[data-order-editor]').forEach(api.attach);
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
            if (price == null || !Number.isInteger(quantity) || quantity < 1 || quantity > 99 || row.service && quantity !== 1) return null;
            amount += price * quantity;
            if (!Number.isSafeInteger(amount)) return null;
        }
        return amount;
    }
    function attach(form) {
        const doc = form.ownerDocument, rows = form.querySelector('[data-lines]');
        if (!rows) return;
        const data = form.dataset, search = form.querySelector('[data-product-search]'), results = form.querySelector('[data-product-results]');
        const searchError = form.querySelector('[data-search-error]'), draftTotal = form.querySelector('[data-draft-total]');
        const previewToken = form.querySelector('[name="PreviewToken"]');
        const currency = new Intl.NumberFormat(doc.documentElement.lang || 'bg', { style: 'currency', currency: 'EUR' });
        let timer, request, sequence = 0;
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
            const header = element('div', null, 'd-flex flex-wrap justify-content-between gap-2 align-items-start');
            const nameHost = element('div', null, 'order-edit-name');
            if (rowData.isService) input('Name', rowData.name, 'text', data.nameLabel, nameHost).maxLength = 100;
            else {
                nameHost.append(element('strong', rowData.name), element('div', rowData.variantLabel || '', 'small text-muted'));
                input('Name', rowData.name, 'hidden', '', nameHost);
                if (rowData.individualManufacture) nameHost.append(element('p', data.customLabel, 'small mb-0'));
            }
            const remove = element('button', data.removeLabel, 'btn btn-sm btn-outline-danger');
            remove.type = 'submit'; remove.name = 'command'; remove.dataset.remove = ''; remove.formNoValidate = true;
            header.append(nameHost, remove); row.append(header);
            const fieldHost = element('div', null, 'order-edit-fields'), quantityHost = element('div'), priceHost = element('div');
            const quantity = input('Quantity', '1', 'number', data.quantityLabel, quantityHost);
            quantity.min = '1'; quantity.max = rowData.isService ? '1' : '99'; quantity.readOnly = !!rowData.isService;
            const price = input('UnitPrice', rowData.unitPrice, 'text', data.priceLabel + ' (€)', priceHost);
            price.inputMode = 'decimal'; price.maxLength = 30;
            const lineTotal = element('strong'); lineTotal.dataset.lineTotal = '';
            const totalHost = element('div', null, 'order-edit-line-total'); totalHost.append(lineTotal);
            fieldHost.append(quantityHost, priceHost, totalHost); row.append(fieldHost);
            if (rowData.isService) input('Comment', '', 'hidden', '', row);
            else {
                const comment = input('Comment', '', 'textarea', data.commentLabel, row); comment.maxLength = 6000; comment.rows = 2;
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
        async function find() {
            const query = search.value.trim(), token = ++sequence;
            if (request) request.abort();
            results.replaceChildren(); results.hidden = true; searchError.textContent = '';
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
                    const button = element('button', item.name + ' — ' + item.variantLabel + ' — ' + currency.format(Number(item.unitPrice)), '');
                    button.type = 'button'; button.addEventListener('click', () => { add(item); results.hidden = true; }); results.append(button);
                });
                results.hidden = false;
            } catch (error) {
                if (error.name !== 'AbortError' && token === sequence) searchError.textContent = data.searchError;
            }
        }
        if (search) {
            search.addEventListener('input', () => { clearTimeout(timer); ++sequence; if (request) request.abort(); timer = setTimeout(find, 300); });
            search.addEventListener('focus', () => { if (results.childElementCount) results.hidden = false; });
            search.addEventListener('keydown', event => { if (event.key === 'Escape') results.hidden = true; });
            doc.addEventListener('click', event => { if (!event.target.closest('.order-editor-search')) results.hidden = true; });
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
    return { cents, total, attach };
});
