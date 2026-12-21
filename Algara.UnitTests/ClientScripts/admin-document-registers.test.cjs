const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
const test = require('node:test');
const source = fs.readFileSync(path.join(__dirname, '../../Algara.Web/wwwroot/js/admin-document-registers.js'), 'utf8');

function fixture(fetch, numbering = true) {
    let timer, focused;
    const control = () => ({
        value: '',
        focus() { focused = this; },
        setCustomValidity(message) { this.error = message; },
        addEventListener(type, handler) { this[type] = handler; }
    });
    const field = control(), id = control(), status = control(), save = control();
    const results = {
        hidden: true,
        replaceChildren(...buttons) {
            this.buttons = buttons;
            this.firstElementChild = buttons[0];
            this.lastElementChild = buttons.at(-1);
        },
        contains(target) { return this.buttons.includes(target); }
    };
    const company = {
        ...control(),
        dataset: { searchUrl: '/companies', eik: 'ЕИК', code: 'Код', selected: 'Избрана', error: 'error', empty: 'empty', count: 'found' },
        querySelector: key => ({
            '#company-search': field, '[data-company-id]': id, '[data-company-status]': status,
            '#company-results': results, 'button[type="submit"]': save
        })[key]
    };
    const series = control(), number = control(), preview = control();
    const invoice = {
        dataset: { next: 'Next', end: 'End', invalid: 'Invalid' },
        querySelector: key => ({ select: series, 'input[inputmode="numeric"]': number, '#number-preview': preview })[key]
    };
    vm.runInNewContext(source, {
        document: {
            addEventListener() {},
            querySelector: key => ({ '[data-own-company]': company, '[data-initial-invoice]': numbering && invoice })[key],
            createElement: control
        },
        fetch, AbortController, setTimeout: fn => { timer = fn; }, clearTimeout: () => { timer = null; }
    });
    return {
        id, save, status, results, field, number, preview, focused: () => focused,
        type(value) { field.value = value; field.input(); return timer?.(); },
        key(key, target = field) { company.keydown({ key, target, preventDefault() {} }); },
        selectSeries(value) { series.value = value; series.change(); },
        setNumber(value) { number.value = value; number.input(); }
    };
}

const company = { n: 87, name: 'Мебели & <Ко>', code: '001090', eik: '000123400' };
const ok = rows => ({ ok: true, json: async () => rows });

test('company search is available before setup, requires an explicit selection and clears it after edits', async () => {
    const requests = [];
    const page = fixture(url => { requests.push(url); return ok([company]); }, false);
    await page.type('Е');
    assert.equal(requests.length, 0);
    await page.type('  Мебели &  ');
    assert.deepEqual(requests, ['/companies?q=' + encodeURIComponent('Мебели &')]);
    assert.equal(page.save.disabled, true);
    page.key('ArrowDown');
    const choice = page.focused();
    assert.equal(choice.type, 'button');
    assert.equal(choice.textContent, 'Мебели & <Ко> · ЕИК 000123400 · Код 001090');
    choice.click();
    assert.equal(+page.id.value, 87);
    assert.equal(page.field.value, company.name);
    assert.equal(page.results.hidden, true);
    assert.equal(page.focused(), page.save);
    assert.equal(page.save.disabled, false);
    await page.type('Друг');
    assert.equal(page.save.disabled, true);
    assert.equal(page.id.value, '');
    page.key('Escape', page.results.buttons[0]);
    assert.equal(page.results.hidden, true);
    assert.equal(page.focused(), page.field);
});

test('stale requests cannot replace company choices, including repeated identical searches', async () => {
    let resolve;
    const page = fixture(() => resolve ? ok([company]) : new Promise(done => { resolve = done; }));
    const pending = page.type('Фирма');
    await page.type('Фирма');
    resolve(ok([]));
    await pending;
    assert.equal(page.results.buttons.length, 1);
    assert.equal(page.status.textContent, 'found · 1');
});

test('company search distinguishes a failed request from a successful empty search', async () => {
    const page = fixture(url => url.endsWith('11') ? ok([]) : { ok: false });
    await page.type('11');
    assert.equal(page.status.textContent, 'empty');
    await page.type('12');
    assert.equal(page.status.textContent, 'error');
    assert.equal(page.results.hidden, true);
    assert.equal(page.save.disabled, true);
});

test('last number preview respects ten-digit issuer padding, range and changes of series', () => {
    const page = fixture();
    page.setNumber('0000000102');
    assert.equal(page.preview.textContent, '');
    page.selectSeries('1');
    assert.equal(page.preview.textContent, 'Next 0000000103');
    assert.equal(page.number.value, '0000000102');
    page.setNumber('9999999999');
    assert.equal(page.preview.textContent, 'End');
    page.setNumber('10000000000');
    assert.equal(page.number.error, 'Invalid');
    page.selectSeries('2');
    assert.equal(page.number.error, '');
    assert.equal(page.preview.textContent, 'Next 10000000001');
});

test('other series support exact signed 64-bit values and reject invalid initial numbers', () => {
    const page = fixture();
    page.selectSeries('4');
    for (const invalid of ['1.5', '0000', '1e10', '-12', '9223372036854775808']) {
        page.setNumber(invalid);
        assert.equal(page.number.error, 'Invalid');
    }
    page.setNumber('9223372036854775806');
    assert.equal(page.preview.textContent, 'Next 9223372036854775807');
    page.setNumber('9223372036854775807');
    assert.equal(page.preview.textContent, 'End');
    page.setNumber('');
    assert.equal(page.preview.textContent, '');
    assert.equal(page.number.error, '');
});
