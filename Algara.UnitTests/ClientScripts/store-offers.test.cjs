const { test } = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const vm = require('node:vm');
const source = fs.readFileSync(require.resolve('../../Algara.Web/wwwroot/js/store-offers.js'), 'utf8');

function node(children = {}, props = {}) {
    const listeners = new Map();
    return {
        querySelector: key => children[key],
        querySelectorAll: key => children[key] || [],
        addEventListener: (type, f) => listeners.set(type, f),
        emit: (type, event = {}) => listeners.get(type)(event),
        ...props
    };
}

function mount(children, globals = {}) {
    const window = node();
    const document = node({ '.store-offers': node(children) }, { documentElement: { lang: 'bg' } });
    vm.runInNewContext(source, { window, document, ...globals });
    return { window, document };
}

test('agreement gates acceptance on load, edits and history navigation', () => {
    const agreement = node({}, { checked: false });
    const accept = node();
    const form = node({ '#agreement': agreement, '[value="Accept"]': accept, '#confirmDecline': {} });
    const { window } = mount({ '.ofReply': form });
    assert.equal(accept.disabled, true);
    agreement.checked = true;
    agreement.emit('change');
    assert.equal(accept.disabled, false);
    agreement.checked = false;
    window.emit('pageshow');
    assert.equal(accept.disabled, true);
});

test('withdrawing an inquiry first opens a confirmation without accepting or submitting', () => {
    let removed = false;
    const content = node();
    const fallback = node({ '.ofDialog': content }, { remove() { removed = true; } });
    const trigger = node({}, { hidden: true });
    const modal = node({}, {
        append(element) { assert.equal(element, content); },
        showModal() { this.open = true; },
        close() { this.open = false; }
    });
    const back = node({}, { hidden: true, closest: () => modal });
    mount({ '.ofReply': node({ '#confirmDecline': modal, '[data-decline]': trigger, '.ofDecline': fallback }),
        'dialog [data-close]': [back] });
    assert.equal(removed, true);
    assert.equal(trigger.hidden, false);
    trigger.emit('click');
    assert.equal(modal.open, true);
    assert.equal(back.hidden, false);
    back.emit('click');
    assert.equal(modal.open, false);
});

test('private link copies the full resolved URL only on explicit click', async () => {
    const url = 'https://example.test/algara/inquiries/access#example';
    const input = { select() {} };
    const button = node({}, { dataset: { copied: 'OK' } });
    const status = {};
    let copied;
    mount({ '#ofLinkBox': node({ input, button, a: { href: url }, '[role="status"]': status }) },
        { navigator: { clipboard: { async writeText(value) { copied = value; } } } });
    assert.equal(input.value, url);
    assert.equal(copied, undefined);
    await button.emit('click');
    assert.equal(copied, url);
    assert.equal(status.textContent, 'OK');
});

test('manual copy remains possible when the clipboard is unavailable', async () => {
    const input = { focus() { this.focused = true; }, select() { this.selected = true; } };
    const button = node({}, { dataset: { manual: 'manual' } });
    const status = {};
    mount({ '#ofLinkBox': node({ input, button, a: { href: 'https://example.test/#example' }, '[role="status"]': status }) },
        { navigator: {} });
    await button.emit('click');
    assert.ok(input.focused && input.selected);
    assert.equal(status.textContent, 'manual');
});

function gate(value) {
    return node({ '#order-access-token': { value }, '[type="submit"]': { disabled: true },
        '[data-missing-link]': { hidden: true }, '[data-language-error]': { hidden: true } });
}

test('missing fragment leaves the access form disabled and explains how to reopen it', () => {
    const form = gate('');
    mount({ '#order-access': form });
    assert.equal(form.querySelector('[type="submit"]').disabled, true);
    assert.equal(form.querySelector('[data-missing-link]').hidden, false);
});

test('language switch restores only the local fragment and sends only the language form', async () => {
    const form = gate('example');
    const selector = { action: '/Language/Select', matches: () => true };
    const posted = [];
    let restored;
    const { document, window } = mount({ '#order-access': form }, {
        FormData: class extends Map { constructor(element) { super(); assert.equal(element, selector); } },
        history: { replaceState(_state, _title, url) { restored = url; } },
        fetch: async (url, options) => { posted.push([url, ...options.body]); return { ok: true }; }
    });
    let reloaded = false;
    window.location = { reload() { reloaded = true; } };
    assert.deepEqual(posted, []);
    assert.equal(form.querySelector('[type="submit"]').disabled, false);
    await document.emit('submit', { target: selector, submitter: { value: 'en' }, preventDefault() {} });
    assert.deepEqual(posted, [['/Language/Select', ['language', 'en']]]);
    assert.equal(restored, '#example');
    assert.equal(reloaded, true);
});

test('date-only mode keeps the exact local time available without changing other pages', () => {
    const time = fs.readFileSync(require.resolve('../../Algara.Web/wwwroot/js/client-time.js'), 'utf8');
    const date = { getAttribute: name => name === 'datetime' ? '2026-03-01T22:30:00Z' : 'Europe/Sofia',
        hasAttribute: name => name === 'data-date-only' };
    const full = { ...date, hasAttribute: () => false };
    vm.runInNewContext(time, { document: { querySelectorAll: () => [date, full] } });
    assert.equal(date.textContent, '02.03.2026');
    assert.equal(date.title, '02.03.2026 00:30');
    assert.equal(full.textContent, date.title);
});
