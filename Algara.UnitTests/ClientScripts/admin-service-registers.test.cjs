const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
const test = require('node:test');

function element(props = {}) {
    return {
        events: {}, dataset: {}, attributes: {},
        addEventListener(type, handler, capture) { this.events[(capture ? 'capture:' : '') + type] = handler; },
        hasAttribute(key) { return Object.hasOwn(this.attributes, key); },
        setAttribute(key, value) { this.attributes[key] = value; },
        removeAttribute(key) { delete this.attributes[key]; },
        ...props
    };
}

function editor(kind, value, storeN) {
    const field = element({ name: kind === 'store' ? 'EditStore.StoreType' : 'DeliveryProductN', value });
    const details = { open: false };
    const button = element({
        textContent: 'Save', closest: () => null,
        before(alert) { form.error = alert; alert.remove = () => { form.error = null; }; },
        focus(options) { this.focusOptions = options; }
    });
    const form = element({
        field, details, button, dataset: { registerForm: kind }, action: '/admin/service-products/' + kind,
        elements: [field, { name: '__RequestVerificationToken', type: 'hidden', value: 'token' }],
        matches: selector => selector === '[data-register-form="' + kind + '"]',
        contains: node => node === button,
        querySelector(selector) {
            if (selector === '[data-save-errors]') return this.error;
            if (selector.startsWith('[type="submit"]')) return button;
        },
        querySelectorAll(selector) {
            if (selector === '[aria-invalid="true"]') return field.hasAttribute('aria-invalid') ? [field] : [];
            return [field];
        },
        closest: selector => ({ 'details': details, '[data-store-n]': form.row, '#document-registers': form.panel })[selector]
    });
    if (storeN) {
        form.elements.push({ name: 'EditStore.StoreN', type: 'hidden', value: storeN });
        form.row = { dataset: { storeN }, form, matches: () => false, querySelector: key => form.matches(key) ? form : null };
    }
    return form;
}

function fragment(forms, version = 'v1') {
    return {
        querySelector(selector) {
            if (selector === '[name="OwnCompany.Version"]') return { value: version };
            return forms.find(f => f.matches(selector)) ??
                forms.find(f => f.row && selector === '[data-store-n="' + f.row.dataset.storeN + '"]')?.row;
        }
    };
}

function fixture() {
    const forms = [editor('services', '3'), editor('company', ''), editor('store', '1', '8'), editor('store', '1', '9')];
    forms[1].panel = { querySelectorAll: () => forms.slice(1) };
    const requests = [], updates = [];
    const notice = element({ hidden: true, label: {}, querySelector(key) { return key === 'span' ? this.label : element(); } });
    const content = fragment(forms);
    const page = element({
        dataset: { failure: 'Unconfirmed', pending: 'Saving', registerSaved: 'Updated', saved: 'Saved', companyDrafts: 'Unsaved warehouse' },
        querySelector: key => key === '[data-register-notice]' ? notice : content.querySelector(key)
    });
    const document = {
        body: {}, querySelector: key => key === '[data-service-registers]' ? page : null,
        querySelectorAll: () => forms, createElement: () => element(),
        dispatchEvent: event => updates.push(event.detail)
    };
    function attach(form, index) {
        forms[index] = form;
        (form.row || form).replaceWith = next => {
            if (form.contains(document.activeElement)) document.activeElement = document.body;
            attach(next.form ?? next, index);
        };
    }
    forms.forEach(attach);
    const fetch = (url, init) => new Promise((resolve, reject) => {
        requests.push({ url, init, resolve, reject, saved: (...fresh) => resolve({
            ok: true, status: 200, headers: { get: key => key === 'X-Algara-Editor' ? 'service-registers' : null },
            text: async () => fragment(fresh)
        }) });
    });
    const DOMParser = class { parseFromString(response) { return response; } };
    const window = element({ fetch, DOMParser });
    const context = vm.createContext({
        document, window, fetch, DOMParser, setTimeout() {}, clearTimeout() {},
        CustomEvent: class { constructor(type, options) { this.type = type; this.detail = options.detail; } },
        FormData: class extends Map { constructor(form) { super(form.elements.map(f => [f.name, f.value])); } }
    });
    for (const script of ['admin-settings.js', 'admin-service-registers.js']) {
        const source = fs.readFileSync(path.join(__dirname, '../../Algara.Web/wwwroot/js', script), 'utf8');
        vm.runInContext(source, context, { filename: script });
    }
    const event = target => ({ target, defaultPrevented: false, preventDefault() { this.defaultPrevented = true; } });
    return {
        forms, requests, updates, notice, page,
        warns() {
            const leaving = event(window);
            window.events.beforeunload(leaving);
            return leaving.defaultPrevented;
        },
        submit(form) {
            document.activeElement = form.button;
            const saving = event(form);
            const result = page.events['capture:submit'](saving);
            form.events.submit(saving);
            assert.equal(saving.defaultPrevented, true, 'save stays on the current page');
            return result;
        }
    };
}

test('saving one store keeps its editor open and leaves another draft protected', async () => {
    const ui = fixture();
    const [, , other, current] = ui.forms;
    assert.equal(ui.warns(), false);
    current.field.value = '3';
    other.field.value = '2';
    const saving = ui.submit(current);
    const fresh = editor('store', '3', '9');
    ui.requests[0].saved(editor('store', '1', '8'), fresh);
    await saving;
    assert.equal(ui.forms[3], fresh);
    assert.equal(fresh.details.open, true);
    assert.equal(fresh.button.focusOptions.preventScroll, true);
    assert.equal(ui.notice.label.textContent, 'Updated');
    assert.equal(ui.forms[2], other);
    assert.equal(other.field.value, '2');
    assert.equal(ui.warns(), true);
    other.field.value = '1';
    assert.equal(ui.warns(), false);
    fresh.field.value = '2';
    assert.equal(ui.warns(), true);
});

test('slow service save protects pending edits and blocks a second POST without a redirect', async () => {
    const ui = fixture();
    const form = ui.forms[0];
    form.field.value = '7';
    const saving = ui.submit(form);
    await ui.submit(form);
    assert.equal(ui.requests.length, 1);
    const { init, saved } = ui.requests[0];
    assert.equal(init.redirect, 'error');
    assert.equal(init.method, 'POST');
    assert.equal(init.headers['X-Algara-Editor'], 'service-registers');
    assert.equal(init.body.get('__RequestVerificationToken'), 'token');
    assert.equal(ui.warns(), true);
    assert.equal(form.inert, true);
    saved(editor('services', '7'));
    await saving;
    assert.equal(ui.warns(), false);
    assert.deepEqual(ui.updates, ['services']);
    assert.equal(ui.notice.hidden, false);
    assert.equal(ui.page.hasAttribute('aria-busy'), false);
});

test('validation stays on the submitted row and a corrected save resets only its baseline', async () => {
    const ui = fixture();
    const form = ui.forms[2];
    form.field.value = '5';
    const saving = ui.submit(form);
    ui.requests[0].resolve({ status: 422, json: async () => ({ errors: { 'EditStore.StoreType': ['Invalid type'] } }) });
    await saving;
    assert.equal(form.error.textContent, 'Invalid type');
    assert.equal(form.field.attributes['aria-invalid'], 'true');
    assert.equal(form.field.value, '5');
    assert.equal(ui.forms[3].error, undefined);
    assert.equal(ui.warns(), true);
    assert.equal(ui.notice.hidden, true);
    form.field.value = '2';
    const corrected = ui.submit(form);
    assert.equal(form.field.hasAttribute('aria-invalid'), false);
    ui.requests[1].saved(editor('store', '2', '8'));
    await corrected;
    assert.equal(ui.warns(), false);
});

test('a lost response or login page never retries a write or clears the draft', async () => {
    for (const reply of [request => request.reject(new Error('offline')),
        request => request.resolve({ ok: true, redirected: true, status: 200 }),
        request => request.resolve({ ok: true, status: 200, headers: { get: () => null } })]) {
        const ui = fixture();
        const form = ui.forms[0];
        form.field.value = '9';
        const saving = ui.submit(form);
        reply(ui.requests[0]);
        await saving;
        assert.equal(ui.requests.length, 1);
        assert.equal(ui.notice.hidden, true);
        assert.equal(form.error.textContent, 'Unconfirmed');
        assert.equal(form.inert, false);
        assert.equal(form.button.textContent, 'Save');
        assert.equal(ui.warns(), true);
    }
});

test('switching company cannot silently discard a pending warehouse edit', async () => {
    const ui = fixture();
    const [, company, store] = ui.forms;
    store.field.value = '2';
    await ui.submit(company);
    assert.equal(ui.requests.length, 0);
    assert.equal(company.error.textContent, 'Unsaved warehouse');
    assert.equal(store.field.value, '2');
    assert.equal(ui.warns(), true);
});
