const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const vm = require('node:vm');
const script = fs.readFileSync(require.resolve('../../Algara.Web/wwwroot/js/admin-standalone.js'), 'utf8');

function node() {
    const listeners = {};
    return {
        value: '', children: [], dataset: {},
        addEventListener(type, fn) { (listeners[type] ??= []).push(fn); },
        fire(type, event) { for (const fn of listeners[type]) fn(event); },
        append(item) { this.children.push(item); },
        replaceChildren() { this.children = []; }
    };
}

function picker(kind) {
    const fields = {}, timer = new Set(), requests = [];
    for (const key of ['customer-query', 'product-query', 'selected-customer', 'custom-service', 'invoice-lines',
        'net', 'vat', 'total', 'standalone-error', 'standalone-empty', 'standalone-hint']) fields[key] = node();
    fields['invoice-lines'].dataset.initial = '[]';
    fields['standalone-editor'] = { ...node(), elements: { RecipientN: node() }, querySelector: node };
    const matches = { customer: node(), product: node() };
    for (const key of Object.keys(matches)) {
        const field = fields[key + '-query'];
        field.dataset.url = '/' + key;
        field.getAttribute = () => key;
    }
    vm.runInNewContext(script, {
        document: { ...node(), createElement: node, getElementById: key => matches[key],
            querySelector: key => fields[key.slice(6, -1)] },
        URL, AbortController, location: { href: 'https://example.test/' },
        setTimeout(fn) { timer.add(fn); return fn; },
        clearTimeout(fn) { timer.delete(fn); },
        fetch(url, options) {
            return new Promise((resolve, reject) => {
                requests.push({ signal: options.signal, term: url.searchParams.get('q'), reject,
                    reply: name => resolve({ ok: true, json: async () => [{ name, price: 12 }] }) });
            });
        }
    });
    const input = fields[kind + '-query'];
    return {
        input, list: matches[kind], requests,
        type(value) { input.value = value; input.fire('input'); },
        start() {
            assert.equal(timer.size, 1);
            const [fn] = timer;
            timer.clear();
            return fn();
        }
    };
}

for (const kind of ['customer', 'product']) {
    test('standalone ' + kind + ' search lets pending requests finish but ignores superseded replies', async () => {
        const ui = picker(kind);
        ui.type('а');
        const first = ui.start();
        ui.type('ал');
        ui.type('алг');
        assert.ok(!ui.requests[0].signal?.aborted);
        ui.requests[0].reply('Стар');
        await first;
        assert.equal(ui.list.hidden, true);
        const second = ui.start();
        ui.type('алгар');
        const third = ui.start();
        ui.type('алг');
        const last = ui.start();
        assert.deepEqual(ui.requests.map(r => r.term), ['а', 'алг', 'алгар', 'алг']);
        ui.requests[3].reply('Алгара');
        await last;
        ui.requests[2].reject(new Error('late failure'));
        ui.requests[1].reply('Стар');
        await Promise.all([second, third]);
        assert.equal(ui.list.hidden, false);
        assert.equal(ui.list.children.length, 1);
        assert.match(ui.list.children[0].textContent, /^Алгара/);
        assert.ok(ui.requests.every(r => !r.signal?.aborted));
    });

    test('standalone ' + kind + ' search stays closed on Escape and reports a current error', async () => {
        const ui = picker(kind);
        ui.type('ал');
        const pending = ui.start();
        ui.input.fire('keydown', { key: 'Escape' });
        assert.ok(!ui.requests[0].signal?.aborted);
        ui.requests[0].reply('Алгара');
        await pending;
        assert.equal(ui.list.hidden, true);
        ui.type('алг');
        const retry = ui.start();
        ui.requests[1].reject(new Error('failed'));
        await retry;
        assert.equal(ui.list.hidden, false);
        assert.match(ui.list.children[0].textContent, /Търсенето не успя/);
    });
}
