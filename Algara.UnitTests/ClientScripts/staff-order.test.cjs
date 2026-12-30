const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');

const source = fs.readFileSync(path.join(__dirname, '../../Algara.Web/wwwroot/js/staff-order.js'), 'utf8');
const ok = items => ({ ok: true, json: async () => items });

function fixture({ admin = false, review = false, error = false, services = false, partner = false, guest = false } = {}) {
    function element(tagName = 'DIV', props = {}) {
        return {
            tagName, handlers: {}, dataset: {}, selectors: {}, children: [], value: '', hidden: false,
            addEventListener(type, fn) { (this.handlers[type] ??= []).push(fn); },
            dispatchEvent(event) { this.fire(event.type); },
            async fire(type, args = {}) {
                const event = { type, target: this, preventDefault() { this.defaultPrevented = true; }, ...args };
                for (const fn of this.handlers[type] || []) await fn(event);
                if (type === 'input' && this !== form) await form.fire(type, { target: this });
                return !!event.defaultPrevented;
            },
            setAttribute(key, value) { this[key] = value; },
            getAttribute(key) { return this[key]; },
            setCustomValidity(message) { this.validityMessage = message; },
            append(...items) { this.children.push(...items); },
            prepend(item) { this.children.unshift(item); },
            replaceChildren(...items) { this.children = items; this.textContent = ''; },
            get childElementCount() { return this.children.length; },
            querySelectorAll(selector) {
                if (selector === 'button') return this.children.flatMap(n => n.tagName === 'BUTTON' ? [n] : n.querySelectorAll('button'));
                return this.selectors[selector] || [];
            },
            querySelector(selector) { return this.querySelectorAll(selector)[0] || null; },
            focus() {
                if (document.activeElement === this) return;
                document.activeElement = this;
                for (const fn of this.handlers.focus || []) fn({ target: this });
            },
            ...props
        };
    }

    const form = element('FORM');
    const fields = {};
    for (const name of ['ScrollY', 'PreviewToken', 'ContactName', 'Phone', 'Email']) fields[name] = element('INPUT', { name });
    fields.ScrollY.value = '730';
    fields.PreviewToken.value = 'verified';
    fields.CustomerUserN = element('SELECT');
    form.elements = { namedItem: name => fields[name] };
    form.dataset.searchUrl = '/admin/orders/create/search';
    const agreement = element('INPUT', { checked: true, name: 'CustomerAgreed' });
    const refresh = element('BUTTON', { value: 'refresh' });
    const language = element('FORM', { action: '/Language/Select' });
    const notice = element('P');
    const office = element(), address = element();
    if (admin) {
        for (const name of ['Method', 'City', 'OfficeCode', 'PostalCode']) fields['Destination.' + name] = element('INPUT');
        fields['Destination.Method'].value = '0';
        form.selectors['[data-staff-office]'] = [office];
        form.selectors['[data-staff-address]'] = [address];
    } else {
        Object.assign(form.dataset, {
            storeStaff: '', choose: 'Select', add: 'Add', stock: 'Stock', pickPartner: 'Select a partner',
            empty: 'No matches', failed: 'Search unavailable', languageError: 'Language unavailable'
        });
        form.selectors['[data-staff-refresh]'] = [refresh];
    }
    if (admin || review) form.selectors['input[type="checkbox"][name="CustomerAgreed"]'] = [agreement];
    if (review) form.selectors['[data-staff-review]'] = [element()];
    if (error) form.selectors['.staff-error[role=alert]'] = [notice];
    const submitted = [];
    form.requestSubmit = button => submitted.push(button);

    const ids = { 'staff-order-form': form };
    const document = element('DOCUMENT', {
        getElementById: id => ids[id], documentElement: { lang: 'en' },
        createElement: tag => element(tag.toUpperCase())
    });
    document.selectors['form.algara-language-selector'] = [language];
    const window = element('WINDOW', {
        location: { origin: 'https://store.test' }, scrollY: 917.8,
        scrollTo(x, y) { this.restored = y; }
    });
    function search(kind, name) {
        const input = element('INPUT', { name, dataset: { search: kind }, 'aria-controls': kind + '-results' });
        const toggle = element('BUTTON', { 'aria-controls': kind });
        const results = ids[kind + '-results'] = element('DIV', { hidden: true });
        const panel = ids[kind] = element('DIV', { hidden: true, selectors: { input: [input] } });
        return { input, results, panel, toggle };
    }
    const products = search('products', 'ProductSearch'), partners = search('partners', 'PartnerSearch');
    if (admin) {
        form.selectors['[data-partner-picker]'] = [partners.panel];
        partners.panel.hidden = partner;
        partners.input.dataset.pickPartner = 'Choose a result';
        if (partner) form.selectors['[data-change-partner]'] = [partners.toggle];
        if (guest) fields.CustomerUserN.dataset.keepContacts = 'true';
    }
    const amounts = [element(), element(), element()];
    const quantities = ['1', '3'].map((value, i) => element('INPUT', { value, defaultValue: value, name: 'Lines[' + i + '].Quantity' }));
    const recalculate = element('BUTTON');
    if (!review) {
        form.selectors['[data-search]'] = [products.input, partners.input];
        form.selectors['[data-staff-change]'] = [products.toggle, partners.toggle];
        form.selectors['[data-staff-quantity]'] = quantities;
        form.selectors['[data-staff-amount]'] = amounts;
        form.selectors['[data-update-quantity]'] = [recalculate];
    }

    const editor = element(), subtotal = element(), serviceRows = [];
    const addService = element('BUTTON', { dataset: { offerAction: 'add-service' } });
    addService.closest = () => addService;
    const addAssembly = element('BUTTON', { dataset: { offerAction: 'add-assembly', serviceRole: 'Stoka.Montaj', productName: 'Монтаж', price: '25.40' } });
    addAssembly.closest = () => addAssembly;
    if (services) {
        function serviceRow(value) {
            const name = element('INPUT', { dataset: { field: 'Name' } });
            const amount = element('INPUT', { value, dataset: { field: 'Amount' } });
            const button = element('BUTTON', { dataset: { offerAction: 'remove-service' } });
            const role = element('SELECT', { dataset: { field: 'ServiceRole' } });
            const row = element('DIV', { name, amount, button, role, selectors: {
                '[data-field]': [name, amount, role], '[data-field="Amount"]': [amount], '[data-field="Name"]': [name], '[data-field="ServiceRole"]': [role],
                '[data-offer-action="remove-service"]': [button]
            } });
            button.closest = selector => selector === '[data-offer-service]' ? row : button;
            row.remove = () => serviceRows.splice(serviceRows.indexOf(row), 1);
            return row;
        }
        serviceRows.push(...['10,03', '2.47', '0'].map(serviceRow));
        const list = element('DIV', { children: serviceRows, selectors: { '[data-offer-service]': serviceRows } });
        editor.selectors['[data-offer-services]'] = [list];
        editor.selectors['[data-offer-action="add-service"]'] = [addService];
        if (admin) editor.selectors['[data-offer-action="add-assembly"]'] = [addAssembly];
        editor.selectors['[data-service-template]'] = [{ content: { firstElementChild: { cloneNode: () => serviceRow('0') } } }];
        form.selectors['[data-staff-service-editor]'] = [editor];
        form.selectors['[data-service-subtotal]'] = [subtotal];
    }

    const timers = new Set(), calls = [];
    const network = { reply: () => ok([]) };
    async function tick() {
        const due = [...timers];
        timers.clear();
        await Promise.all(due.map(fn => fn()));
    }
    vm.runInNewContext(source, {
        document, window, URL, AbortController,
        Event: class { constructor(type) { this.type = type; } },
        Option: class { constructor(text, value) { this.value = value; } },
        FormData: class { constructor(form, submitter) { this.form = form; this.submitter = submitter; } },
        setTimeout(fn) { timers.add(fn); return fn; }, clearTimeout(fn) { timers.delete(fn); },
        fetch(url, options) { calls.push({ url, options }); return network.reply(); }
    });
    return { form, fields, agreement, window, document, language, notice, refresh, submitted, office, address,
        products, partners, quantities, amounts, recalculate, editor, serviceRows, addService, addAssembly, subtotal, calls, network, tick };
}

test('staff orders add separate configured assembly services and invalidate the signed preview', async () => {
    const { editor, addAssembly, serviceRows, fields } = fixture({ admin: true, services: true });
    await editor.fire('click', { target: addAssembly });
    await editor.fire('click', { target: addAssembly });
    assert.equal(serviceRows.length, 5);
    for (const [index, row] of serviceRows.entries()) {
        if (index < 3) continue;
        assert.equal(row.role.value, 'Stoka.Montaj');
        assert.equal(row.role.name, 'Services[' + index + '].ServiceRole');
        assert.equal(row.name.value, 'Монтаж');
        assert.equal(row.amount.value, '25.40');
    }
    assert.equal(fields.PreviewToken.value, '');
});

test('admin retains automatic catalogue lookup, scroll restoration and office/address switching', async () => {
    const { network, calls, tick, products, form, window, fields, office, address, agreement } = fixture({ admin: true });
    network.reply = () => ok([{ command: 'add:7:2', label: 'Exact variant', stock: '3' }]);
    await tick();
    assert.equal(calls.length, 1);
    assert.equal(calls[0].url.searchParams.get('kind'), 'products');
    const [add, details] = products.results.children[0].children;
    assert.equal(add.value, 'add:7:2');
    assert.equal(add.formNoValidate, true);
    assert.equal(details.children[1].textContent, 'Наличност: 3');
    await window.fire('load');
    assert.equal(window.restored, 730);
    assert.equal(await form.fire('submit'), false);
    assert.equal(fields.ScrollY.value, 918);
    for (const method of [2, 4, 3, 5, 1, 0]) {
        fields.PreviewToken.value = 'old';
        agreement.checked = true;
        fields['Destination.Method'].value = String(method);
        await fields['Destination.Method'].fire('change');
        assert.equal(office.hidden, ![2, 4].includes(method));
        assert.equal(address.hidden, [0, 2, 4].includes(method));
        assert.equal(fields['Destination.PostalCode'].required, false);
        assert.equal(fields['Destination.OfficeCode'].children[0].value, '');
        assert.equal(fields.PreviewToken.value, '');
        assert.equal(agreement.checked, false);
    }
});

test('storefront loads products only on demand and uses localized commands for the exact variant', async () => {
    const { products, document, tick, calls, network, fields } = fixture();
    await tick();
    assert.equal(calls.length, 0);
    network.reply = () => ok([{ command: 'add:42:8', label: '<Fabric>', stock: '7' }]);
    await products.toggle.fire('click');
    assert.equal(products.panel.hidden, false);
    assert.equal(document.activeElement, products.input);
    await tick();
    const [add, details] = products.results.children[0].children;
    assert.equal(add.textContent, 'Add');
    assert.equal(add.name, 'command');
    assert.equal(add.value, 'add:42:8');
    assert.equal(add.formNoValidate, true);
    assert.equal(details.children[0].textContent, '<Fabric>');
    assert.equal(details.children[1].textContent, 'Stock: 7');
    assert.equal(fields.PreviewToken.value, 'verified');
    await products.input.fire('keydown', { key: 'ArrowDown' });
    assert.equal(document.activeElement, add);
    await products.results.fire('keydown', { key: 'Escape' });
    assert.equal(products.results.hidden, true);
    assert.equal(products.input['aria-expanded'], 'false');
    assert.equal(document.activeElement, products.input);
});

test('partner search requires a selection, waits for three characters and ignores out-of-order results', async () => {
    const { partners: { input, results, toggle }, network, tick, calls } = fixture();
    await toggle.fire('click');
    input.value = 'AB';
    await input.fire('input');
    await tick();
    assert.equal(calls.length, 0);
    assert.equal(input.validityMessage, 'Select a partner');
    let release;
    network.reply = () => new Promise(resolve => { release = resolve; });
    input.value = 'ABC';
    await input.fire('input');
    const first = tick();
    input.value = ' ABCD ';
    await input.fire('input');
    assert.equal(calls[0].options.signal.aborted, true);
    network.reply = () => ok([{ command: 'partner:4', label: 'Current' }]);
    await tick();
    release(ok([{ command: 'partner:3', label: 'Stale' }]));
    await first;
    assert.equal(calls[1].url.searchParams.get('kind'), 'partners');
    assert.equal(calls[1].url.searchParams.get('q'), 'ABCD');
    assert.equal(results.children.length, 1);
    assert.equal(results.children[0].value, 'partner:4');
    assert.equal(results.children[0].textContent, 'Select — Current');
    await toggle.fire('click');
    assert.equal(input.value, '');
    assert.equal(input.validityMessage, '');
});

test('storefront distinguishes no search matches from a failed lookup', async () => {
    const { partners: { input, results }, tick, network } = fixture();
    input.value = 'app';
    await input.fire('input');
    await tick();
    assert.equal(results.textContent, 'No matches');
    network.reply = () => ({ ok: false });
    await input.fire('input');
    await tick();
    assert.equal(results.textContent, 'Search unavailable');
});

for (const admin of [false, true]) {
    const view = admin ? 'admin' : 'storefront';
    test(view + ' copies only the selected account contact and invalidates the preview', async () => {
        const { fields, agreement } = fixture({ admin });
        const choose = async (value, dataset) => {
            fields.CustomerUserN.selectedOptions = [{ value, dataset }];
            await fields.CustomerUserN.fire('change');
            return [fields.ContactName.value, fields.Phone.value, fields.Email.value];
        };
        const customer = { contact: 'Customer', phone: '0888', email: 'a@example.test' };
        assert.deepEqual(await choose('3', customer), ['Customer', '0888', 'a@example.test']);
        assert.equal(fields.PreviewToken.value, '');
        if (admin) assert.equal(agreement.checked, false);
        assert.deepEqual(await choose('4', { contact: 'Other' }), ['Other', '', '']);
        assert.deepEqual(await choose('', {}), [admin ? 'Other' : '', '', '']);
    });

    test(view + ' sums service prices including zero and suppresses invalid totals', async () => {
        const { editor, serviceRows, subtotal } = fixture({ admin, services: true });
        assert.equal(subtotal.textContent, '€12.50');
        assert.equal(serviceRows[1].amount.name, 'Services[1].Amount');
        serviceRows[1].amount.value = '0,123';
        await editor.fire('input');
        assert.equal(subtotal.textContent, '—');
    });
}

test('service additions focus the new row, enforce the limit and reindex after removal', async () => {
    const { editor, serviceRows, addService, subtotal, fields, document } = fixture({ services: true });
    const second = serviceRows[1];
    assert.equal(await editor.fire('click', { target: serviceRows[0].button }), true);
    assert.equal(second.name.name, 'Services[0].Name');
    assert.equal(second.button.value, 'RemoveService:0');
    assert.equal(subtotal.textContent, '€2.47');
    assert.equal(fields.PreviewToken.value, '');
    for (let i = 0; i < 19; ++i) await editor.fire('click', { target: addService });
    assert.equal(serviceRows.length, 20);
    assert.equal(document.activeElement, serviceRows[19].name);
    assert.equal(addService.disabled, true);
});

test('quantity changes hide stale prices until every quantity matches the server again', async () => {
    const { form, fields, quantities, amounts, recalculate } = fixture();
    assert.equal(recalculate.hidden, true);
    const change = async (index, value) => {
        quantities[index].value = value;
        await quantities[index].fire('input');
    };
    await change(0, '5');
    assert.equal(fields.PreviewToken.value, '');
    assert.equal(recalculate.hidden, false);
    assert.ok(amounts.every(amount => amount.hidden));
    await change(1, '4');
    await change(0, '1');
    assert.equal(recalculate.hidden, false);
    await change(1, '3');
    assert.ok(amounts.every(amount => !amount.hidden));
    assert.equal(recalculate.hidden, true);
    assert.equal(fields.PreviewToken.value, '');
    fields.PreviewToken.value = 'new';
    await form.fire('input', { target: { name: 'Destination.SettlementCode' } });
    assert.equal(fields.PreviewToken.value, '');
});

test('storefront blocks implicit submits and keeps validation focus over saved scroll', async () => {
    const { form, fields, document, window, notice } = fixture({ error: true });
    await window.fire('load');
    assert.equal(document.activeElement, notice);
    assert.equal(window.restored, undefined);
    assert.equal(await form.fire('submit'), true);
    assert.equal(fields.ScrollY.value, '730');
    assert.equal(await form.fire('submit', { submitter: { value: 'preview' } }), false);
    assert.equal(fields.ScrollY.value, 918);
});

test('storefront review requires an explicit submitter and retains the token when agreement changes', async () => {
    const { form, fields, agreement, window, calls, tick } = fixture({ review: true });
    await window.fire('load');
    await tick();
    assert.equal(window.restored, undefined);
    assert.equal(calls.length, 0);
    await agreement.fire('input');
    assert.equal(fields.PreviewToken.value, 'verified');
    assert.equal(await form.fire('submit'), true);
    assert.equal(await form.fire('submit', { submitter: { value: 'submit' } }), false);
    assert.equal(fields.ScrollY.value, 0);
});

test('changing storefront language refreshes the draft without saving and reports failures in place', async () => {
    const { form, language, calls, network, refresh, submitted } = fixture({ review: true });
    const submitter = { name: 'language', value: 'bg' };
    network.reply = () => ({ type: 'opaqueredirect', ok: false });
    assert.equal(await language.fire('submit', { submitter }), true);
    assert.equal(calls[0].url, '/Language/Select');
    assert.equal(calls[0].options.redirect, 'manual');
    assert.equal(calls[0].options.body.submitter, submitter);
    assert.deepEqual(submitted, [refresh]);
    network.reply = () => ({ ok: false });
    await language.fire('submit', { submitter });
    assert.deepEqual(submitted, [refresh]);
    assert.equal(form.children[0].role, 'alert');
    assert.equal(form.children[0].textContent, 'Language unavailable');
});

test('admin partner picker keeps the selected partner and signed preview on cancellation', async () => {
    const { partners: { toggle, input, panel, results }, fields, agreement, network, tick, document } = fixture({ admin: true, partner: true });
    assert.equal(panel.hidden, true);
    assert.equal(input.validityMessage, '');
    assert.equal(toggle.textContent, 'Смени');
    await toggle.fire('click');
    assert.equal(panel.hidden, false);
    assert.equal(document.activeElement, input);
    assert.equal(toggle['aria-expanded'], 'true');
    assert.equal(input.validityMessage, 'Choose a result');
    input.value = 'ABCD';
    await input.fire('input');
    network.reply = () => ok([{ command: 'partner:45', label: 'ABCD · Partner' }]);
    await tick();
    const [option] = results.children;
    assert.equal(option.name, 'command');
    assert.equal(option.value, 'partner:45');
    assert.equal(option.dataset.adminRefresh, '');
    assert.equal(option.formNoValidate, true);
    await toggle.fire('click');
    assert.equal(input.validityMessage, '');
    assert.equal(input.value, '');
    assert.equal(results.childElementCount, 0);
    assert.equal(panel.hidden, true);
    assert.equal(toggle['aria-expanded'], 'false');
    assert.equal(document.activeElement, toggle);
    assert.equal(fields.PreviewToken.value, 'verified');
    assert.equal(agreement.checked, true);
});

test('Escape cancels a pending partner lookup and ignores the stale response', async () => {
    const { partners: { toggle, input, panel, results }, network, tick, calls } = fixture({ admin: true, partner: true });
    await tick();
    await toggle.fire('click');
    let resolve;
    network.reply = () => new Promise(done => { resolve = done; });
    input.value = 'ABC';
    await input.fire('input');
    const pending = tick();
    assert.equal(await input.fire('keydown', { key: 'Escape' }), true);
    assert.equal(calls.at(-1).options.signal.aborted, true);
    resolve(ok([{ command: 'partner:1', label: 'Old' }]));
    await pending;
    assert.equal(panel.hidden, true);
    assert.equal(results.childElementCount, 0);
    assert.equal(input.validityMessage, '');
});

test('admin starts with a visible partner search and requires a result when no partner is selected', async () => {
    const { partners: { input, panel }, tick, calls } = fixture({ admin: true });
    assert.equal(panel.hidden, false);
    assert.equal(input.validityMessage, 'Choose a result');
    input.value = 'AB';
    await input.fire('input');
    await tick();
    assert.equal(calls.some(c => c.url.searchParams.get('kind') === 'partners'), false);
});

test('selecting an account for a guest inquiry retains all contact details and invalidates the signed preview', async () => {
    const { fields, agreement } = fixture({ admin: true, partner: true, guest: true });
    const details = [fields.ContactName, fields.Phone, fields.Email];
    const original = ['Guest', '089123', 'guest@example.test'];
    details.forEach((field, index) => field.value = original[index]);
    fields.CustomerUserN.selectedOptions = [{ value: '7', dataset: { contact: 'Other', phone: '0888', email: 'account@example.test' } }];
    await fields.CustomerUserN.fire('change');
    assert.deepEqual(details.map(f => f.value), original);
    assert.equal(fields.PreviewToken.value, '');
    assert.equal(agreement.checked, false);
});
