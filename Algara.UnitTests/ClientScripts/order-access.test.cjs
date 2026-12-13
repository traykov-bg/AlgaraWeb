const { test } = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const vm = require('node:vm');
const source = fs.readFileSync(require.resolve('../../Algara.Web/wwwroot/js/order-access.js'), 'utf8');

function gate({ receipt = false, hash = '#example', ok = true } = {}) {
    const pathname = receipt ? '/shop/Checkout/Access' : '/shop/inquiries/access';
    const token = { value: '' };
    const open = { disabled: true };
    const panel = { hidden: false };
    const missing = { hidden: true };
    const error = { hidden: true };
    const form = {
        matches: () => false,
        querySelector: key => ({
            '#order-access-token': token,
            '[type="submit"]': open,
            '[data-missing-link]': receipt ? null : missing,
            '[data-language-error]': error
        })[key]
    };
    const document = {
        documentElement: { lang: 'bg' },
        getElementById: id => id === 'order-access' ? form : null,
        querySelector: key => receipt && ({
            '#receipt [data-open-link]': panel,
            '#receipt [data-missing-link]': missing
        })[key],
        addEventListener(type, fn) { this[type] = fn; }
    };
    const posted = [];
    const urls = [];
    const location = { pathname, hash, reload() { this.reloaded = true; } };
    const selector = { action: '/shop/Language/Select', matches: key => key === '.algara-language-selector' };
    vm.runInNewContext(source, {
        window: { location }, document,
        FormData: class extends Map {
            constructor(element) {
                super([['returnUrl', pathname]]);
                assert.equal(element, selector);
            }
        },
        history: { replaceState(_state, _title, url) { urls.push(url); } },
        fetch: async (url, options) => {
            posted.push([url, options.method, options.mode, ...options.body]);
            return { ok };
        }
    });
    function changeLanguage(value) {
        let prevented = false;
        const request = document.submit({
            target: selector, submitter: { value }, preventDefault() { prevented = true; }
        });
        assert.ok(prevented, 'the native language form must not navigate away from the access link');
        return request;
    }
    return { document, form, open, token, panel, missing, error, location, posted, urls, changeLanguage };
}

test('missing fragments leave inquiry access disabled and replace the order form with its missing-link panel', () => {
    for (const receipt of [false, true]) {
        const page = gate({ receipt, hash: '' });
        assert.equal(page.open.disabled, true);
        assert.equal(page.missing.hidden, false);
        assert.equal(page.panel.hidden, receipt);
        assert.deepEqual(page.posted, []);
        assert.equal(page.document.submit, undefined);
    }
});

test('opening a link clears the fragment without posting and allows the explicit access form submission', async () => {
    const page = gate({ receipt: true });
    assert.equal(page.token.value, 'example');
    assert.deepEqual(page.urls, [page.location.pathname]);
    assert.equal(page.open.disabled, false);
    assert.equal(page.panel.hidden, false);
    assert.equal(page.missing.hidden, true);
    await page.document.submit({ target: page.form, submitter: page.open, preventDefault: assert.fail });
    assert.deepEqual(page.posted, []);
});

test('only the language form is sent, and a successful change restores the local fragment before reload', async () => {
    for (const receipt of [false, true]) {
        const page = gate({ receipt });
        await page.changeLanguage('bg');
        assert.deepEqual(page.posted, []);
        const pending = page.changeLanguage('en');
        assert.equal(page.open.disabled, true);
        await page.changeLanguage('en');
        await pending;
        assert.deepEqual(page.posted, [['/shop/Language/Select', 'POST', 'same-origin',
            ['returnUrl', page.location.pathname], ['language', 'en']]]);
        assert.deepEqual(page.urls, [page.location.pathname, '#example']);
        assert.equal(page.location.reloaded, true);
    }
});

test('failed language selection keeps the fragment out of the URL and allows opening the original link', async () => {
    const page = gate({ receipt: true, ok: false });
    await page.changeLanguage('en');
    assert.equal(page.open.disabled, false);
    assert.equal(page.error.hidden, false);
    assert.equal(page.location.reloaded, undefined);
    assert.equal(page.token.value, 'example');
    assert.deepEqual(page.urls, [page.location.pathname]);
});
