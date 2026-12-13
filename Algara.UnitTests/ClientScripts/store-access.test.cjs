const { test } = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const vm = require('node:vm');
const source = fs.readFileSync(require.resolve('../../Algara.Web/wwwroot/js/store-access.js'), 'utf8');

function mount(respond, picture) {
    const listeners = {};
    const input = () => ({
        focus() { this.focused = true; },
        setAttribute(name, value) { this[name] = value; },
        getAttribute(name) { return this[name]; },
        removeAttribute(name) { delete this[name]; }
    });
    const button = Object.assign(input(), {
        'aria-controls': 'loginModalPassword', 'aria-pressed': 'false',
        dataset: { show: 'Show', hide: 'Hide' },
        closest: () => button
    });
    const email = input();
    const password = input();
    const messages = ['Email', 'Password'].map(fieldError => ({ dataset: { fieldError } }));
    const form = {
        id: 'loginModalForm', elements: { Email: email, Password: password, TimeZoneOffset: {} },
        dataset: { error: 'Try again' }, action: '/Account/Login',
        matches: selector => selector === '[data-access-login]',
        querySelectorAll: () => messages, querySelector: () => button,
        reset() { password.value = ''; }
    };
    const submit = {};
    const alert = {};
    const location = { origin: 'https://algara.test', assign(url) { this.destination = url; } };
    const document = {
        getElementById: id => ({
            loginModalForm: form, loginModalSubmit: submit, loginModalAlert: alert, loginModalPassword: password
        })[id],
        querySelector: key => key === '[data-access-fallback]' ? picture : null,
        querySelectorAll: () => [form],
        addEventListener(name, callback) { listeners[name] = callback; }
    };
    const requests = [];
    vm.runInNewContext(source, {
        document, window: {}, location, URL,
        Date: class { getTimezoneOffset() { return -120; } },
        FormData: class { constructor(from) { this.from = from; } },
        fetch: async (url, options) => {
            requests.push({ url, options });
            return { ok: true, json: respond };
        }
    });
    const send = () => listeners.submit({ target: form, preventDefault() {} });
    return { listeners, form, button, email, password, messages, submit, send, requests, alert, location };
}

test('show and hide password stay scoped to the modal and reset when it closes', () => {
    const { listeners, password, button, email } = mount();
    const modal = { target: { id: 'loginModal' } };
    listeners['shown.bs.modal'](modal);
    assert.equal(email.focused, true);
    listeners.click({ target: button });
    assert.equal(password.type, 'text');
    assert.equal(button['aria-label'], 'Hide');
    password.value = 'example';
    listeners['hidden.bs.modal'](modal);
    assert.equal(password.type, 'password');
    assert.equal(password.value, '');
    assert.equal(button['aria-label'], 'Show');
    assert.equal(button['aria-pressed'], 'false');
});

test('modal submission retains the entire form and timezone, blocks duplicates and shows field and general errors', async () => {
    const page = mount(() => ({ success: false, errors: { Email: ['Invalid'], '': ['Try another address'] } }));
    page.form.elements.TimeZoneOffset.value = '';
    await Promise.all([page.send(), page.send()]);
    assert.equal(page.requests.length, 1);
    const { url, options } = page.requests[0];
    assert.equal(url, '/Account/Login');
    assert.equal(options.body.from, page.form);
    assert.equal(options.headers['X-Requested-With'], 'XMLHttpRequest');
    assert.equal(page.form.elements.TimeZoneOffset.value, 120);
    assert.equal(page.email['aria-invalid'], 'true');
    assert.equal(page.email.focused, true);
    assert.equal(page.messages[0].textContent, 'Invalid');
    assert.equal(page.alert.textContent, 'Try another address');
    assert.equal(page.submit.disabled, false);
});

test('full-page form submits normally with a fresh timezone offset', async () => {
    const page = mount();
    page.form.id = 'loginForm';
    page.form.elements.TimeZoneOffset.value = '';
    await page.listeners.submit({ target: page.form, preventDefault() { assert.fail(); } });
    assert.equal(page.form.elements.TimeZoneOffset.value, 120);
    assert.equal(page.requests.length, 0);
});

test('sign-in accepts local destinations including a receipt anchor but never navigates to another origin', async () => {
    for (const [redirectUrl, expected] of [
        ['/Checkout/Details?n=512#rxAccount', 'https://algara.test/Checkout/Details?n=512#rxAccount'],
        ['//other.test', '/'], ['https://other.test', '/'], ['javascript:alert(1)', '/']
    ]) {
        const page = mount(() => ({ success: true, redirectUrl }));
        await page.send();
        assert.equal(page.location.destination, expected);
    }
});

test('invalid responses show the localized fallback and allow a retry', async () => {
    const page = mount(() => { throw new SyntaxError(); });
    await page.send();
    assert.equal(page.alert.hidden, false);
    assert.equal(page.alert.textContent, 'Try again');
    assert.equal(page.submit.disabled, false);
    assert.equal(page.location.destination, undefined);
});

test('broken pictures never leave a product label on the decorative fallback', () => {
    for (const complete of [true, false]) {
        let removed = false;
        const picture = {
            complete, naturalWidth: 0, dataset: { accessFallback: '/chair.webp' },
            parentElement: { querySelector: () => ({ remove() { removed = true; } }) },
            addEventListener(name, handler) { this[name] = handler; }
        };
        mount(null, picture);
        if (!complete) picture.error();
        assert.equal(removed, true);
        assert.equal(picture.src, '/chair.webp');
    }
});
