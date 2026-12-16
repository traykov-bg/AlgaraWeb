(function (root) {
    'use strict';

    function cents(value) {
        const text = String(value ?? '').trim();
        if (!/^\d{1,9}(?:[.,]\d{1,2})?$/.test(text)) return null;
        const parts = text.replace(',', '.').split('.');
        const amount = Number(parts[0]) * 100 + Number((parts[1] || '').padEnd(2, '0'));
        return amount <= 99999999900 ? amount : null;
    }
    function totals(lines, services, delivery) {
        let goods = 0, extras = 0;
        for (const line of lines) {
            const price = cents(line.price), quantity = String(line.quantity).trim();
            if (price === null || price <= 0 || !/^\d{1,2}$/.test(quantity) || Number(quantity) < 1) { goods = null; break; }
            goods += price * Number(quantity);
        }
        for (const service of services) {
            const amount = cents(service);
            if (amount === null) { extras = null; break; }
            extras += amount;
        }
        const pending = String(delivery ?? '').trim() === '';
        const transport = pending ? 0 : cents(delivery);
        return { goods, services: extras, delivery: transport, pending,
            total: goods === null || extras === null || transport === null ? null : goods + extras + transport };
    }

    // A generation guard also protects against transports that do not honor AbortSignal.
    function createSearch(fetchProducts, render) {
        let generation = 0, controller;
        return {
            cancel() { generation++; controller?.abort(); },
            async run(value) {
                const current = ++generation;
                controller?.abort();
                const query = String(value || '').trim();
                if (query.length < 2 || query.length > 100) { render('hint', []); return; }
                controller = new AbortController();
                render('loading', []);
                try {
                    const items = await fetchProducts(query, controller.signal);
                    if (current !== generation) return;
                    if (!Array.isArray(items) || items.length > 30) throw new Error('Invalid search result');
                    render(items.length ? 'results' : 'empty', items);
                } catch (error) {
                    if (current === generation && error.name !== 'AbortError') render('error', []);
                }
            }
        };
    }

    // Move the single decision controls, preserving entered text and posted names.
    function bindDraft(form, existing) {
        const draft = form.querySelector('[data-offer-draft]');
        if (!draft) return;
        const prepare = form.querySelector('[data-prepare-offer]');
        const collapse = form.querySelector('[data-hide-offer]');
        const reasonLink = form.querySelector('[data-show-reason]');
        const note = form.querySelector('[data-offer-note]');
        const noteHome = form.querySelector('[data-note-home]');
        const agreement = form.querySelector('[data-offer-agreement]');
        const agreementHome = form.querySelector('[data-agreement-home]');
        const fields = draft.querySelector('[data-draft-fields]');
        draft.querySelector('summary').hidden = true;
        const setOpen = open => {
            draft.open = open;
            prepare.hidden = open;
            collapse.hidden = !open;
            reasonLink.hidden = !open;
            (open ? fields : noteHome).append(note);
            if (!existing && agreement) {
                (open ? fields : agreementHome).append(agreement);
                agreementHome.hidden = true;
            }
        };
        prepare.addEventListener('click', () => {
            setOpen(true);
            // Do not open the phone keyboard or jump to the bottom of the record.
            collapse.focus({ preventScroll: true });
        });
        collapse.addEventListener('click', () => {
            setOpen(false);
            prepare.focus({ preventScroll: true });
        });
        reasonLink.addEventListener('click', () => reveal(note.querySelector('textarea')));
        setOpen(draft.open);
    }

    function reveal(input) {
        input.focus({ preventScroll: true });
        input.scrollIntoView({ block: 'nearest' });
    }

    function bindActions(form, signal) {
        const doc = form.ownerDocument;
        const existing = form.dataset.existingOffer?.toLowerCase() === 'true';
        bindDraft(form, existing);
        const agreement = form.querySelector('#staff-agreement');
        const messages = JSON.parse(form.dataset.fieldMessages || '{}');
        const dialog = form.closest('dialog');
        const summaries = form.querySelectorAll('[data-action-error]');
        const isDraft = command => command === 'Offer' || command === 'Complete' && !existing;
        const area = command => isDraft(command) ? 'draft' : command === 'Complete' ? 'decision' : 'processing';
        const summaryFor = command => form.querySelector('[data-action-error="' + area(command) + '"]');
        const field = (row, key) => row.querySelector('[data-field="' + key + '"]');
        const inputFor = name => Array.from(form.elements).find(e => e.name === name && e.type !== 'hidden');
        const invalid = new Map();
        const editor = form.querySelector('[data-offer-editor]');
        const automaticNames = new WeakSet();
        function assemblyName(row) {
            if (!editor) return;
            const name = field(row, 'Name');
            if (field(row, 'ServiceRole').value === editor.dataset.assemblyRole) {
                if (!name.value.trim() && editor.dataset.assemblyName) {
                    name.value = editor.dataset.assemblyName;
                    automaticNames.add(name);
                    if (invalid.has(name)) {
                        clearField(name);
                        for (const summary of summaries) if (!summary.hidden) report(summary);
                    }
                }
            } else if (automaticNames.delete(name)) {
                name.value = '';
            }
        }
        form.querySelectorAll('[data-offer-service]').forEach(assemblyName);
        form.addEventListener('change', event => {
            if (event.target.dataset.field === 'ServiceRole') assemblyName(event.target.closest('[data-offer-service]'));
        });
        function clearField(input) {
            input.removeAttribute('aria-invalid');
            input.removeAttribute('aria-describedby');
            input.classList.remove('input-validation-error');
            invalid.get(input).remove();
            invalid.delete(input);
        }
        function clearErrors() {
            for (const input of invalid.keys()) clearField(input);
            form.querySelectorAll('[data-field-error]').forEach(label => label.remove());
            for (const summary of summaries) {
                summary.hidden = true;
                summary.replaceChildren();
            }
        }
        function fieldError(name, message) {
            const input = inputFor(name);
            if (!input || invalid.has(input)) return;
            input.setAttribute('aria-invalid', 'true');
            const label = doc.createElement('span');
            label.className = 'text-danger d-block';
            label.dataset.fieldError = name;
            label.id = input.id + '-validation';
            label.textContent = message;
            input.setAttribute('aria-describedby', label.id);
            (input.closest('.form-check, .offer-search-bar') || input).after(label);
            invalid.set(input, label);
        }
        // Keep feedback at the action. Only an explicit click moves to a distant field.
        function report(summary) {
            if (!summary) return;
            summary.replaceChildren();
            summary.hidden = !invalid.size;
            if (!invalid.size) return;
            const [input, label] = invalid.entries().next().value;
            const jump = doc.createElement('button');
            jump.type = 'button';
            jump.className = 'btn btn-link';
            const name = input.labels?.[0]?.textContent.trim().replace(/\s*\*.*/, '');
            jump.textContent = (input === agreement || !name ? '' : name + ' · ') + label.textContent;
            jump.addEventListener('click', () => {
                const details = input.closest('details');
                if (details && !details.open) form.querySelector('[data-prepare-offer]').click();
                reveal(input);
            });
            summary.append(jump);
        }
        function validateAction(command) {
            clearErrors();
            const value = name => inputFor(name)?.value.trim() || '';
            if (!value('Note')) fieldError('Note', messages.required);
            if (isDraft(command)) {
                const lines = form.querySelectorAll('[data-offer-line]');
                if (!lines.length) fieldError('ProductSearch', messages.items);
                lines.forEach((row, i) => {
                    const quantity = field(row, 'Quantity').value, price = cents(field(row, 'UnitPrice').value);
                    if (!/^[0-9]{1,2}$/.test(quantity) || Number(quantity) < 1) fieldError('Lines['+i+'].Quantity', messages.quantity);
                    if (price === null || price <= 0) fieldError('Lines['+i+'].UnitPrice', messages.price);
                    if ((field(row, 'IndividualManufacture').checked || price !== cents(field(row, 'CatalogUnitPrice').value)) && !field(row, 'Comment').value.trim()) fieldError('Lines['+i+'].Comment', messages.comment);
                });
                form.querySelectorAll('[data-offer-service]').forEach((row,i) => {
                    assemblyName(row);
                    const name = field(row, 'Name').value;
                    if (editor && field(row, 'ServiceRole').value === editor.dataset.assemblyRole && !editor.dataset.assemblyName)
                        fieldError('Services['+i+'].ServiceRole', editor.dataset.noAssembly);
                    else if (!name.trim()) fieldError('Services['+i+'].Name', messages.required);
                    else if (name.length > 100) fieldError('Services['+i+'].Name', messages.invalid);
                    if (cents(field(row,'Amount').value) === null) fieldError('Services['+i+'].Amount', messages.invalid);
                });
                if (value('DeliveryAmount') && cents(value('DeliveryAmount')) === null) fieldError('DeliveryAmount',messages.invalid);
                if (!value('Terms')) fieldError('Terms', messages.required);
                if (!value('Description')) fieldError('Description', messages.required);
            }
            if (command === 'Complete' && agreement && !agreement.checked) fieldError('Agreement', messages.agreement);
            if (invalid.size) report(summaryFor(command));
            return invalid.size === 0;
        }
        form.addEventListener('input', event => {
            automaticNames.delete(event.target);
            if (!invalid.has(event.target)) return;
            clearField(event.target);
            for (const summary of summaries) if (!summary.hidden) report(summary);
        });
        form.addEventListener('offer-rows-changed', clearErrors);
        form.addEventListener('keydown', event => {
            // Search handles Enter locally. Other single-line inputs must not send an offer.
            if (event.key === 'Enter' && event.target.matches('input:not([type=checkbox])')) event.preventDefault();
        });
        form.addEventListener('submit', event => {
            if (!event.submitter?.dataset?.offerAction && !validateAction(event.submitter?.value)) { event.preventDefault(); return; }
            const scroll = form.querySelector('[name="ScrollY"]');
            if (scroll) scroll.value = String(Math.min(1000000, Math.max(0, Math.round(dialog?.scrollTop ?? root.scrollY))));
        });
        const errors = Object.entries(JSON.parse(form.dataset.fieldErrors || '{}'));
        if (errors.length) {
            clearErrors();
            for (const [name, message] of errors) fieldError(name, message);
        }
        const summary = summaryFor(form.dataset.lastCommand);
        if (invalid.size) report(summary);
        else if (summary && errors.length) {
            summary.hidden = false;
            summary.textContent = messages.invalid;
        }
        const alert = form.closest('[data-admin-editor]')?.querySelector('[data-form-error]');
        if (summary && alert) {
            summary.hidden = false;
            summary.append(alert);
        }
        const scroll = Number(form.dataset.restoreScroll);
        if (form.dataset.draftError?.toLowerCase() === 'true') doc.defaultView.requestAnimationFrame(() => {
            if (signal?.aborted || !form.isConnected) return;
            if (!dialog && scroll > 0 && scroll <= 1000000) doc.defaultView.scrollTo(0, scroll);
            if (summary && !summary.hidden) summary.scrollIntoView({ block: 'nearest' });
        });
    }

    function init(editor, signal) {
        const form = editor.closest('form');
        const lineList = editor.querySelector('[data-offer-lines]');
        const serviceList = editor.querySelector('[data-offer-services]');
        const lineTemplate = editor.querySelector('[data-line-template]');
        const serviceTemplate = editor.querySelector('[data-service-template]');
        if (!form || !lineTemplate?.content || !serviceTemplate?.content || !root.fetch || !root.AbortController) return;
        const searchInput = editor.querySelector('#product-search');
        const results = editor.querySelector('[data-search-results]');
        const searchStatus = editor.querySelector('[data-search-status]');
        const status = editor.querySelector('[data-editor-status]');
        const delivery = editor.querySelector('#offer-delivery');
        const money = new Intl.NumberFormat(document.documentElement.lang || 'bg', { style: 'currency', currency: 'EUR' });
        const lines = () => Array.from(lineList.querySelectorAll('[data-offer-line]'));
        const services = () => Array.from(serviceList.querySelectorAll('[data-offer-service]'));
        const field = (row, key) => row.querySelector('[data-field="' + key + '"]');
        const display = amount => amount === null ? '—' : money.format(amount / 100);
        let timer;
        const orderLink = form.querySelector('[data-create-order]');
        const warning = form.querySelector('[data-accepted-warning]');
        function lockOrder() {
            if (!orderLink) return;
            orderLink.removeAttribute('href'); orderLink.setAttribute('aria-disabled', 'true');
            orderLink.classList.add('disabled'); warning.hidden = false;
        }
        if (form.dataset.draftError?.toLowerCase() === 'true') lockOrder();
        function showResults(show) { results.hidden = !show; searchInput.setAttribute('aria-expanded', String(show)); }
        showResults(false);
        searchInput.addEventListener('focus', () => showResults(true));
        document.addEventListener('click', event => {
            showResults(event.target === searchInput || !!event.target.closest('[data-offer-action="search"]'));
        }, { signal });
        function reindex() {
            for (const [rows, prefix, idPrefix, command] of [[lines(), 'Lines', 'line', 'Remove'], [services(), 'Services', 'service', 'RemoveService']]) {
                rows.forEach((row, index) => {
                    for (const input of row.querySelectorAll('[data-field]')) {
                        input.name = prefix + '[' + index + '].' + input.dataset.field;
                        if (input.type !== 'hidden') input.id = idPrefix + '-' + index + '-' + input.dataset.field;
                    }
                    for (const label of row.querySelectorAll('[data-label-field]')) label.htmlFor = idPrefix + '-' + index + '-' + label.dataset.labelField;
                    row.querySelector('[data-offer-action]').value = command + ':' + index;
                });
            }
            // Keep all local operations out of submit/HTML validation, including freshly cloned rows.
            for (const button of editor.querySelectorAll('[data-offer-action]')) button.type = 'button';
        }
        function updateTotals() {
            const sum = totals(lines().map(row => ({ quantity: field(row, 'Quantity').value, price: field(row, 'UnitPrice').value })),
                services().map(row => field(row, 'Amount').value), delivery.value);
            for (const [selector, amount] of [['goods', sum.goods], ['services', sum.services], ['delivery', sum.delivery], ['grand', sum.total]])
                editor.querySelector('[data-' + selector + '-total]').textContent = selector === 'delivery' && sum.pending ? '—' : display(amount);
            editor.querySelector('[data-total-note]').textContent = sum.total === null ? editor.dataset.invalid : sum.pending ? editor.dataset.pending : '';
            editor.querySelector('[data-empty-lines]').hidden = lines().length > 0;
            for (const button of results.querySelectorAll('button')) button.disabled = lines().length >= 30;
            editor.querySelector('[data-offer-action="add-service"]').disabled = services().length >= 20;
        }
        function changed(structural = false) {
            if (structural) form.dispatchEvent(new Event('offer-rows-changed'));
            lockOrder();
            const agreement = form.querySelector('#staff-agreement');
            if (agreement) agreement.checked = false;
            reindex(); updateTotals();
        }
        function appendLine(choice) {
            if (lines().length >= 30) { status.textContent = editor.dataset.limit; return; }
            if (!choice || !Number.isInteger(choice.productN) || choice.productN < 1 ||
                (choice.variantN !== null && choice.variantN !== undefined && (!Number.isInteger(choice.variantN) || choice.variantN < 1)) ||
                !Number.isFinite(choice.catalogUnitPrice)) { searchStatus.textContent = editor.dataset.searchError; return; }
            const row = lineTemplate.content.firstElementChild.cloneNode(true);
            const values = { ProductN: choice.productN, VariantN: choice.variantN ?? '', Name: choice.name ?? '', VariantName: choice.variantName ?? '',
                Sku: choice.sku ?? '', CatalogUnitPrice: choice.catalogUnitPrice, Quantity: 1, UnitPrice: choice.catalogUnitPrice, Comment: '' };
            for (const [key, value] of Object.entries(values)) field(row, key).value = String(value);
            field(row, 'IndividualManufacture').checked = !!choice.individualManufacture;
            row.querySelector('[data-line-title]').textContent = choice.name || '';
            row.querySelector('[data-line-variant]').textContent = [choice.variantName, choice.sku].filter(Boolean).join(' · ');
            row.querySelector('[data-catalog-price]').textContent = money.format(choice.catalogUnitPrice);
            lineList.append(row); showResults(false); changed(true);
            searchStatus.textContent = editor.dataset.added + ' ' + (choice.name || '');
            field(row, 'Quantity').focus({ preventScroll: true });
        }
        const search = createSearch(async (query, signal) => {
            const url = new URL(editor.dataset.searchUrl, root.location.href);
            url.searchParams.set('q', query);
            const response = await root.fetch(url, { signal, credentials: 'same-origin', cache: 'no-store', headers: { Accept: 'application/json' } });
            if (!response.ok || response.redirected || !response.headers.get('content-type')?.includes('application/json')) throw new Error('Search unavailable');
            return await response.json();
        }, (state, items) => {
            results.replaceChildren();
            results.setAttribute('aria-busy', String(state === 'loading'));
            searchStatus.textContent = ({ hint: editor.dataset.searchHint, loading: editor.dataset.searching,
                empty: editor.dataset.empty, error: editor.dataset.searchError })[state] || '';
            for (const choice of items) {
                const row = document.createElement('div'); row.className = 'offer-search-result';
                const button = document.createElement('button'); button.type = 'button'; button.className = 'btn btn-outline-primary btn-sm';
                button.textContent = editor.dataset.addLabel; button.disabled = lines().length >= 30;
                button.addEventListener('click', () => appendLine(choice));
                const label = document.createElement('span');
                label.textContent = [choice.name, choice.variantName, choice.sku].filter(Boolean).join(' · ') + ' · ' + money.format(choice.catalogUnitPrice);
                row.append(button, label); results.append(row);
            }
        });
        function searchNow() { showResults(true); clearTimeout(timer); return search.run(searchInput.value); }
        searchInput.addEventListener('input', () => {
            clearTimeout(timer); search.cancel(); results.replaceChildren();
            results.setAttribute('aria-busy', 'false'); searchStatus.textContent = editor.dataset.searchHint;
            timer = setTimeout(searchNow, 300);
        });
        searchInput.addEventListener('keydown', event => {
            if (event.key === 'Enter' && !event.isComposing) { event.preventDefault(); searchNow(); }
            if (event.key === 'Escape' && !results.hidden) {
                event.preventDefault(); clearTimeout(timer); search.cancel(); showResults(false);
                results.setAttribute('aria-busy', 'false'); searchStatus.textContent = '';
            }
        });
        editor.addEventListener('click', event => {
            const button = event.target.closest('[data-offer-action]');
            if (!button || !editor.contains(button)) return;
            event.preventDefault();
            switch (button.dataset.offerAction) {
                case 'search': searchNow(); break;
                case 'add-choice':
                    try { appendLine(JSON.parse(button.dataset.choice)); } catch { searchStatus.textContent = editor.dataset.searchError; }
                    break;
                case 'remove-line':
                    button.closest('[data-offer-line]').remove(); changed(true); status.textContent = editor.dataset.removed;
                    searchInput.focus({ preventScroll: true }); break;
                case 'add-service': {
                    if (services().length >= 20) { status.textContent = editor.dataset.limit; break; }
                    const row = serviceTemplate.content.firstElementChild.cloneNode(true);
                    serviceList.append(row); changed(true); field(row, 'Name').focus({ preventScroll: true }); break;
                }
                case 'remove-service':
                    button.closest('[data-offer-service]').remove(); changed(true); status.textContent = editor.dataset.removed;
                    editor.querySelector('[data-offer-action="add-service"]').focus({ preventScroll: true }); break;
            }
        });
        form.addEventListener('input', event => {
            if (event.target === searchInput) return;
            if (editor.contains(event.target) || ['Terms', 'Description'].includes(event.target.name)) changed();
        });
        form.addEventListener('change', event => { if (editor.contains(event.target) && (event.target.type === 'checkbox' || event.target.tagName === 'SELECT')) changed(); });
        reindex(); updateTotals(); editor.querySelector('[data-offer-summary]').hidden = false;
        const cancel = () => { clearTimeout(timer); search.cancel(); };
        root.addEventListener('pagehide', cancel, { signal });
        signal?.addEventListener('abort', cancel, { once: true });
    }
    if (typeof module !== 'undefined' && module.exports) module.exports = { cents, totals, createSearch, init, bindActions };
    if (typeof document !== 'undefined') {
        function attach(scope, signal) {
            scope.querySelectorAll('form[data-offer-form]').forEach(form => {
                const editor = form.querySelector('[data-offer-editor]');
                if (editor) init(editor, signal);
                if (form.querySelector('[data-offer-note]')) bindActions(form, signal);
            });
        }
        attach(document);
        document.addEventListener('admin:editor', event => attach(event.detail.root, event.detail.signal));
    }
})(typeof window === 'undefined' ? globalThis : window);
