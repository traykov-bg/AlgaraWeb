const test = require('node:test');
const assert = require('node:assert/strict');
const { readFileSync } = require('node:fs');
const { runInNewContext } = require('node:vm');
const source = readFileSync(require.resolve('../../Algara.Web/wwwroot/js/admin-work.js'), 'utf8');

function list() {
    const pending = [], events = {}, changes = [];
    const form = {
        action: '/admin/orders', values: { search: '', delivery: '', status: 'Confirmed', pageSize: 20 },
        addEventListener(key, listener) { events[key] = listener; }
    };
    const results = {
        setAttribute() { this.busy = true; }, removeAttribute() { this.busy = false; },
        replaceChildren(...rows) { this.rows = rows; }
    };
    const document = {
        addEventListener() {},
        querySelector(key) { return key === '[data-work-results]' ? results : form; }
    };
    const location = { href: 'https://store.test/admin/orders?page=4', assign(url) { this.redirect = url; } };
    const history = { replaceState(_, title, url) { changes.push(url); } };
    class FormData { constructor(el) { return Object.entries(el.values); } }
    class DOMParser { parseFromString(row) { return { querySelector: () => ({ childNodes: [row] }) }; } }
    function fetch(url, { signal }) {
        return new Promise(resolve => pending.push({
            signal, url, finish(row) { resolve({ ok: true, text: async () => row }); },
            redirect() { resolve({ ok: true, redirected: true }); }
        }));
    }
    runInNewContext(source, {
        document, window: {}, location, history, FormData, DOMParser, URL, URLSearchParams, fetch, AbortController, clearTimeout
    });
    const submit = () => events.submit({ preventDefault() {} });
    return { form, results, changes, pending, submit, location };
}

test('changing order filters preserves the selected status and restarts paging', async () => {
    const ui = list();
    Object.assign(ui.form.values, { delivery: 'SpeedyOffice', search: 'Варна' });
    ui.submit();
    ui.pending[0].finish('Варна');
    await new Promise(resolve => setImmediate(resolve));
    const query = ui.changes[0].searchParams;
    assert.equal(query.get('status'), 'Confirmed');
    assert.equal(query.get('delivery'), 'SpeedyOffice');
    assert.equal(query.get('pageSize'), '20');
    assert.equal(query.get('search'), 'Варна');
    assert.equal(query.has('page'), false);
    assert.equal(ui.results.busy, false);
});

test('a late response cannot replace rows and counts for a different delivery method', async () => {
    const ui = list();
    ui.submit();
    ui.form.values.delivery = 'EcontAddress';
    ui.submit();
    assert.equal(ui.pending[0].signal.aborted, true);
    ui.pending[1].finish('Адрес');
    ui.pending[0].finish('Стар отговор');
    await new Promise(resolve => setImmediate(resolve));
    assert.deepEqual(ui.results.rows, ['Адрес']);
    assert.equal(ui.changes.length, 1);
    assert.equal(ui.changes[0].searchParams.get('delivery'), 'EcontAddress');
});

test('expired sign-in uses normal navigation without inserting the login form', async () => {
    const ui = list();
    ui.submit();
    ui.pending[0].redirect();
    await new Promise(resolve => setImmediate(resolve));
    assert.equal(ui.results.rows, undefined);
    assert.equal(ui.location.redirect, ui.pending[0].url.href);
});
