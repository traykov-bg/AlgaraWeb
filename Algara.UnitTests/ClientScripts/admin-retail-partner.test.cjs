const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
const test = require('node:test');
const source = fs.readFileSync(path.join(__dirname, '../../Algara.Web/wwwroot/js/admin-retail-partner.js'), 'utf8');

function fixture(fetch) {
    let timer, focused;
    function control() {
        return {
            addEventListener(type, handler) { this[type] = handler; },
            focus() { focused = this; }
        };
    }
    const field = control();
    const status = {};
    const list = {
        replaceChildren(...rows) {
            this.rows = rows;
            this.firstElementChild = rows[0];
            this.lastElementChild = rows.at(-1);
        },
        contains(target) { return this.rows.includes(target); }
    };
    const form = Object.assign(control(), {
        dataset: { searchUrl: '/find', empty: 'empty', error: 'error', count: 'found' },
        querySelector: key => ({ '[data-retail-code]': field, '#retail-results': list, '[data-retail-status]': status })[key]
    });
    vm.runInNewContext(source, {
        document: { querySelector: () => form, createElement: control, addEventListener() {} }, fetch, AbortController,
        clearTimeout: () => { timer = null; }, setTimeout: fn => { timer = fn; }
    });
    return {
        field, list, status, focused: () => focused,
        type(value) { field.value = value; field.input(); return timer?.(); },
        key(key, target = field) { form.keydown({ key, target, preventDefault() {} }); }
    };
}

test('retail lookup encodes names, preserves zeroes and offers keyboard selection', async () => {
    const requests = [];
    const site = { code: '000014', name: 'Ива & Петър <b>' };
    const page = fixture(async url => {
        requests.push(url);
        return { ok: true, json: async () => [site] };
    });
    await page.type('и');
    assert.equal(requests.length, 0);
    await page.type('  Ива &  ');
    assert.deepEqual(requests, ['/find?q=' + encodeURIComponent('Ива &')]);
    page.key('ArrowDown');
    assert.equal(page.focused(), page.list.rows[0]);
    assert.equal(page.list.rows[0].type, 'button');
    page.list.rows[0].click();
    assert.equal(page.field.value, '000014');
    assert.equal(page.focused(), page.field);
    assert.equal(page.status.textContent, '000014 · Ива & Петър <b>');
    assert.equal(page.list.hidden, true);
});

test('older responses do not replace the results of a newer search', async () => {
    let finish;
    const page = fixture(url => url.endsWith('10') ? new Promise(done => { finish = done; }) :
        { ok: true, json: async () => [{ code: '11', name: 'Updated' }] });
    const slow = page.type('10');
    await page.type('11');
    finish({ ok: true, json: async () => [] });
    await slow;
    assert.equal(page.list.rows[0].textContent, '11 · Updated');
    page.key('Escape', page.list.rows[0]);
    assert.equal(page.list.hidden, true);
    assert.equal(page.focused(), page.field);
});

test('retail lookup distinguishes an empty result from an unavailable search', async () => {
    const page = fixture(async url => ({ ok: url.endsWith('12'), json: async () => [] }));
    await page.type('12');
    assert.equal(page.status.textContent, 'empty');
    await page.type('13');
    assert.equal(page.status.textContent, 'error');
    assert.equal(page.field.value, '13');
    assert.equal(page.list.hidden, true);
});
