const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');

const source = fs.readFileSync(path.join(__dirname, '../../Algara.Web/wwwroot/js/admin-sale-recipient.js'), 'utf8');

function dialogTest() {
    const nodes = [], requests = [], selected = [];
    function element() {
        const events = {};
        return {
            addEventListener(name, fn) { events[name] = fn; },
            send(name, target) { events[name]({ target, preventDefault() {} }); },
            setAttribute() {}, append() {}, remove() {}, querySelector() { return null; },
            replaceChildren(sheet) { this.sheet = sheet; },
            showModal() { this.open = true; }, close() { this.open = false; events.close(); }
        };
    }
    const document = { ...element(), body: element(), createElement() {
        const node = element();
        nodes.push(node);
        return node;
    }};
    const link = { href: '/admin/documents/prepare/recipient', closest() { return this; },
        dispatchEvent(event) { selected.push(event.detail); } };
    const sheet = { querySelector() { return { focus() {} }; }, dispatchEvent() {} };
    const browser = {
        document, window: { HTMLDialogElement: true },
        FormData: class { constructor(form) { this.form = form; } },
        CustomEvent: class { constructor(name, options) { this.name = name; this.detail = options.detail; } },
        DOMParser: class { parseFromString() { return { querySelector() { return sheet; } }; } },
        fetch(url, options) { return new Promise(resolve => requests.push({ url, options, resolve })); }
    };
    vm.runInNewContext(source, browser);
    document.send('click', link);
    const [dialog, panel, message] = nodes;
    const respond = async (data, redirected = false) => {
        requests.at(-1).resolve({ ok: true, redirected, headers: { get: () => data ? 'application/json' : 'text/html' },
            text: async () => '', json: async () => data });
        await new Promise(resolve => setImmediate(resolve));
    };
    return { selected, dialog, panel, message, respond, requests, form: element() };
}

test('creating a buyer posts only the catalog form and applies one successful response', async () => {
    const { panel, selected, dialog, requests, respond, form } = dialogTest();
    await respond();
    assert.ok(dialog.open && panel.sheet);
    panel.send('submit', form);
    panel.send('submit', form);
    assert.deepEqual(requests.map(r => r.options.method), ['GET', 'POST']);
    assert.equal(requests[1].options.body.form, form);
    assert.equal(requests[1].options.headers['X-Requested-With'], 'XMLHttpRequest');
    await respond({ n: 37, name: 'Фирма' });
    assert.equal(dialog.open, false);
    assert.deepEqual(selected, [{ n: 37, name: 'Фирма' }]);
});

test('a duplicate never changes the receipt until an existing buyer is chosen', async () => {
    const { panel, selected, dialog, respond, form, requests } = dialogTest();
    await respond();
    panel.send('submit', form);
    await respond();
    assert.ok(dialog.open);
    assert.equal(selected.length, 0);
    panel.send('click', { closest: s => s === '[data-sale-match]' ?
        { dataset: { saleMatch: '43', name: 'Клиент' } } : null });
    assert.equal(selected[0].n, '43');
    assert.equal(requests.length, 2);
    assert.equal(dialog.open, false);
});

test('a redirected catalog response never selects a buyer', async () => {
    const { panel, selected, dialog, message, respond, form } = dialogTest();
    await respond();
    panel.send('submit', form);
    await respond({ n: 37, name: 'Фирма' }, true);
    assert.equal(selected.length, 0);
    assert.ok(dialog.open && message.textContent.includes('Проверете'));
});
