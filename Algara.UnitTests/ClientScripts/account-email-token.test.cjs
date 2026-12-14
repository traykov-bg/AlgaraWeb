const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
const test = require('node:test');

const source = fs.readFileSync(path.join(__dirname, '../../Algara.Web/wwwroot/js/account-email-token.js'), 'utf8');
const token = '0123456789abcdef0123456789abcdef.' + 'A'.repeat(43);

function open({ hash = '', retained = '', hasForm = true, mode = 'entry', ok = true, change = false } = {}) {
    const input = { value: retained };
    const button = { disabled: true };
    const message = change ? { hidden: true, dataset: { title: 'Incomplete link' } } : { hidden: true };
    const panel = change ? { hidden: true } : null;
    const heading = { textContent: 'Confirm your new email' };
    const languageError = { hidden: true };
    const posted = [];
    const replacements = [];
    let submissions = 0;
    const form = {
        dataset: { accountEmailToken: mode },
        matches: () => false,
        querySelector: (selector) => { assert.equal(selector, 'input[name="Token"]'); return input; },
        querySelectorAll: (selector) => { assert.equal(selector, 'button[type="submit"]'); return [button]; },
        submit: () => submissions++
    };
    const location = { hash, pathname: '/Account/ConfirmEmail', search: '', reload() { this.reloaded = true; } };
    const selector = { action: '/Language/Select', matches: key => key === '.algara-language-selector' };
    const document = {
        documentElement: { lang: 'bg' },
        getElementById: key => key === 'auHeading' ? heading : null,
        querySelector: key => ({
            '[data-account-email-token]': hasForm ? form : null,
            '[data-token-content]': panel,
            '[data-token-missing]': message,
            '[data-language-error]': languageError
        })[key],
        addEventListener(type, handler) { this[type] = handler; }
    };
    vm.runInNewContext(source, {
        document,
        window: { location, history: { replaceState: (...args) => replacements.push(args) } },
        FormData: class extends Map {
            constructor(element) {
                super([['returnUrl', location.pathname]]);
                assert.equal(element, selector);
            }
        },
        fetch: async (url, options) => {
            posted.push([url, options.method, options.mode, ...options.body]);
            return { ok };
        }
    });
    function language(value) {
        let prevented = false;
        const request = document.submit({
            target: selector, submitter: { value }, preventDefault() { prevented = true; }
        });
        assert.ok(prevented);
        return request;
    }
    return { input, button, message, replacements, get submissions() { return submissions; },
        document, form, location, language, languageError, posted, panel, heading };
}

test('email changes show help instead of a form if the link is missing or malformed', () => {
    for (const hash of ['', '#partial']) {
        const page = open({ hash, change: true });
        assert.equal(page.panel.hidden, true);
        assert.equal(page.message.hidden, false);
        assert.equal(page.heading.textContent, 'Incomplete link');
        assert.equal(page.button.disabled, true);
        assert.equal(page.input.value, '');
    }
});

test('the change form is visible on first open and on a correctable password retry', () => {
    for (const options of [{ hash: '#' + token }, { retained: token, mode: 'retry' }]) {
        const page = open({ change: true, ...options });
        assert.equal(page.panel.hidden, false);
        assert.equal(page.message.hidden, true);
        assert.equal(page.heading.textContent, 'Confirm your new email');
        assert.equal(page.button.disabled, false);
        assert.equal(page.submissions, 0);
    }
});

test('a canonical fragment is moved into the POST form and removed from browser history without submitting', () => {
    const page = open({ hash: '#' + token });
    assert.equal(page.input.value, token);
    assert.equal(page.replacements.length, 1);
    assert.equal(page.replacements[0][2], '/Account/ConfirmEmail');
    assert.equal(page.submissions, 0);
    assert.equal(page.button.disabled, false);
    assert.equal(page.message.hidden, true);
});

test('an error page retains the posted token but performs no automatic confirmation', () => {
    const page = open({ retained: token, mode: 'retry' });
    assert.equal(page.input.value, token);
    assert.equal(page.replacements.length, 0);
    assert.equal(page.submissions, 0);
    assert.equal(page.button.disabled, false);
    assert.equal(page.document.submit, undefined);
    assert.equal(page.location.reloaded, undefined);
});

test('only the language selector is posted when switching a fresh link, with the original fragment kept local', async () => {
    const page = open({ hash: '#' + token });
    await page.document.submit({ target: page.form, submitter: page.button, preventDefault: assert.fail });
    await page.language('bg');
    assert.deepEqual(page.posted, []);
    const switching = page.language('en');
    assert.equal(page.button.disabled, true);
    await page.language('en');
    await switching;
    assert.deepEqual(page.posted, [['/Language/Select', 'POST', 'same-origin',
        ['returnUrl', page.location.pathname], ['language', 'en']]]);
    assert.deepEqual(page.replacements.map(args => args[2]), [page.location.pathname, '#' + token]);
    assert.equal(page.location.reloaded, true);
    assert.equal(page.submissions, 0);
});

test('a language error keeps the link usable without restoring the fragment', async () => {
    const page = open({ hash: '#' + token, ok: false });
    await page.language('en');
    assert.equal(page.button.disabled, false);
    assert.equal(page.languageError.hidden, false);
    assert.equal(page.input.value, token);
    assert.deepEqual(page.replacements.map(args => args[2]), [page.location.pathname]);
    assert.equal(page.location.reloaded, undefined);
});

test('language switching never reloads a POST or exposes a retained form value', () => {
    for (const options of [{ mode: 'retry', hash: '#' + token }, { retained: token }, { mode: '', hash: '#' + token }]) {
        const page = open(options);
        assert.equal(page.input.value, token);
        assert.equal(page.document.submit, undefined);
        assert.equal(page.replacements.some(args => args[2].includes(token)), false);
        assert.deepEqual(page.posted, []);
    }
});

for (const [name, value] of [
    ['missing token', ''], ['encoded fragment', '%30' + token.slice(1)], ['additional parameter', token + '&next=other'],
    ['noncanonical padding bits', token.slice(0, -1) + 'B'], ['padded base64', token + '='],
    ['invalid id', 'z' + token.slice(1)], ['unexpected whitespace', token + ' ']
]) test(name + ' is rejected without submitting', () => {
    const page = open({ hash: value ? '#' + value : '' });
    assert.equal(page.input.value, '');
    assert.equal(page.button.disabled, true);
    assert.equal(page.message.hidden, false);
    assert.equal(page.submissions, 0);
});

test('an invalid new fragment cannot reuse a retained previous token', () => {
    const page = open({ hash: '#invalid', retained: token });
    assert.equal(page.input.value, '');
    assert.equal(page.button.disabled, true);
});

test('the script is inert on unrelated pages', () => {
    const page = open({ hash: '#unrelated', hasForm: false });
    assert.equal(page.replacements.length, 0);
    assert.equal(page.submissions, 0);
});
