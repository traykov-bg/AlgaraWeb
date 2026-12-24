const test = require('node:test');
const assert = require('node:assert/strict');
const { readFileSync } = require('node:fs');
const { runInNewContext } = require('node:vm');
const script = require.resolve('../../Algara.Web/wwwroot/js/admin-external-advance.js');
const { breakdown } = require(script);

test('external advance basis uses the full gross amount and assigns the residual cents to VAT', () => {
    assert.deepEqual(breakdown('360,00'), { amount: 36000, net: 30000, vat: 6000 });
    assert.deepEqual(breakdown('0.03'), { amount: 3, net: 3, vat: 0 });
    assert.deepEqual(breakdown('1.5'), { amount: 150, net: 125, vat: 25 });
    for (const bad of ['', '.01', '-1', '120,555', '10e2', '1.000,00']) assert.equal(breakdown(bad), null);
});

function open(fetch) {
    function control(value = '') {
        const label = {};
        return { value, files: [], label, closest: () => label, focus() {}, classList: { add() {}, toggle() {} },
            setAttribute(key, value) { this[key] = value; }, removeAttribute(key) { delete this[key]; },
            addEventListener(event, callback) { this[event] = callback; }, setCustomValidity(value) { this.error = value; } };
    }
    const fields = {
        number: control(), amount: control('125,50'), confirmed: control(), original: control(),
        invoiceDate: { ...control(), min: '2026-03-01', max: '2026-03-17' }
    };
    Object.defineProperty(fields.original, 'value', { set(value) { if (value === '') this.files = []; } });
    const ui = { '[type=submit]': control() };
    for (const field of ['net', 'vat', 'check', 'attachment', 'file-name', 'file-preview', 'file-remove'])
        ui['[data-' + field + ']'] = control();
    ui['[data-registration-error]'] = control();
    const form = {
        ...control(), closest: () => form, querySelector: key => ui[key], elements: { namedItem: key => fields[key] },
        dataset: { expected: '125.50', counter: '2', checkNumber: fetch ? '/check-number' : undefined, payment: '19' }
    };
    const window = control();
    const revoked = [];
    runInNewContext(readFileSync(script, 'utf8'), {
        window, Blob, fetch, AbortSignal, document: { querySelector: () => form },
        URL: { createObjectURL: () => 'blob:' + revoked.length, revokeObjectURL: url => revoked.push(url) }
    });
    function set(field, value) { fields[field].value = value; fields[field].input(); }
    function attach(name = 'original.pdf', size = 100, type = 'application/pdf') {
        fields.original.files = [{ name, size, type }];
        fields.original.change();
    }
    function agree() { fields.confirmed.checked = true; fields.confirmed.change(); }
    return { ui, fields, set, attach, agree, window, revoked, submit: ui['[type=submit]'] };
}

test('file and confirmation are mandatory, and every changed field invalidates confirmation', () => {
    const { fields, set, attach, agree, submit, ui } = open();
    set('number', '0000000070');
    set('invoiceDate', '2026-03-01');
    agree();
    assert.equal(submit.disabled, true);
    attach();
    assert.equal(fields.confirmed.checked, false);
    agree();
    assert.equal(submit.disabled, false);
    for (const [field, value] of [['number', '0000000071'], ['invoiceDate', '2026-03-17'], ['amount', '125.50']]) {
        set(field, value);
        assert.equal(fields.confirmed.checked, false);
        assert.equal(submit.disabled, true);
        agree();
        assert.equal(submit.disabled, false);
    }
    assert.equal(ui['[data-net]'].value, '104,58');
    assert.equal(ui['[data-vat]'].value, '20,92');
    attach('replacement.png', 100, 'image/png');
    assert.equal(submit.disabled, true);
    agree();
    ui['[data-file-remove]'].click();
    assert.equal(submit.disabled, true);
    assert.equal(fields.confirmed.label.hidden, true);
    assert.equal(ui['[data-file-preview]'].href, undefined);
});

test('missing invoice details and original are marked invalid independently until supplied', () => {
    const { fields, set, attach, ui, submit } = open();
    for (const name of ['number', 'invoiceDate', 'original'])
        assert.equal(fields[name]['aria-invalid'], 'true', name);
    assert.equal(fields.amount['aria-invalid'], 'false');
    set('amount', '');
    assert.equal(fields.amount['aria-invalid'], 'true');
    for (const [name, value] of [['invoiceDate', '2026-03-10'], ['amount', '125.50'], ['number', '0000000010']]) {
        set(name, value);
        assert.equal(fields[name]['aria-invalid'], 'false', name);
        assert.equal(fields.original['aria-invalid'], 'true');
        assert.equal(submit.disabled, true);
    }
    attach();
    assert.equal(fields.original['aria-invalid'], 'false');
    set('number', '');
    assert.equal(fields.number['aria-invalid'], 'true');
    assert.equal(fields.confirmed.disabled, true);
    ui['[data-file-remove]'].click();
    assert.equal(fields.original['aria-invalid'], 'true');
    assert.equal(fields.number['aria-invalid'], 'true');
});

test('clearing the date takes priority over the next number and keeps the file for reconfirmation', () => {
    const { fields, ui, set, attach, agree, submit } = open();
    set('number', '0000000010');
    set('invoiceDate', '2026-03-10');
    attach();
    const original = fields.original.files[0];
    const preview = ui['[data-file-preview]'].href;
    agree();
    assert.equal(submit.disabled, false);
    set('invoiceDate', '');
    assert.equal(fields.invoiceDate['aria-invalid'], 'true');
    assert.match(ui['[data-check]'].textContent, /дата/iu);
    assert.doesNotMatch(ui['[data-check]'].textContent, /№0000000011/);
    assert.equal(fields.confirmed.checked, false);
    assert.equal(fields.confirmed.disabled, true);
    assert.equal(submit.disabled, true);
    set('invoiceDate', '2026-03-10');
    assert.equal(fields.invoiceDate['aria-invalid'], 'false');
    assert.match(ui['[data-check]'].textContent, /№0000000011/);
    assert.equal(fields.original.files[0], original);
    assert.equal(ui['[data-file-preview]'].href, preview);
    assert.equal(fields.confirmed.disabled, false);
    assert.equal(fields.confirmed.checked, false);
    assert.equal(submit.disabled, true);
    agree();
    assert.equal(submit.disabled, false);
});

test('invalid period, number, mismatched total or unsuitable file cannot be confirmed', () => {
    const { set, attach, fields, submit } = open();
    set('number', '0000000090');
    set('invoiceDate', '2026-03-01');
    attach();
    for (const [field, bad] of [['number', '90'], ['number', '0000000000'], ['number', '000000009X'],
        ['invoiceDate', '2026-02-28'], ['invoiceDate', '2026-03-18'], ['amount', '125.49']]) {
        const ok = fields[field].value;
        set(field, bad);
        assert.ok(fields[field].error);
        assert.equal(fields.confirmed.disabled, true);
        set(field, ok);
        assert.equal(fields.confirmed.disabled, false);
    }
    for (const [name, size, type] of [['fake.html', 100], ['empty.pdf', 0], ['huge.jpg', 5242881, 'image/jpeg'],
        ['mismatch.png', 100, 'image/jpeg'], ['unknown.pdf', 100, ''], ['renamed.pdf', 100, 'text/html']]) {
        attach(name, size, type);
        assert.equal(submit.disabled, true);
        assert.equal(fields.confirmed.disabled, true);
    }
    attach('copy.JPG', 500, 'image/jpeg');
    assert.equal(fields.confirmed.disabled, false);
});

test('checking an occupied number keeps the original attached when correcting it to a free number', async () => {
    const calls = [];
    const { ui, set, attach, fields, agree, submit } = open(async url => {
        calls.push(url);
        return { ok: true, json: async () => ({ available: url.endsWith('0000000003') }) };
    });
    set('invoiceDate', '2026-03-10');
    attach();
    set('number', '0000000002');
    assert.equal(fields.confirmed.disabled, true);
    await new Promise(setImmediate);
    assert.match(fields.number.error, /0000000002 вече е използван/);
    assert.equal(fields.confirmed.disabled, true);
    set('number', '0000000003');
    assert.equal(ui['[data-registration-error]'].hidden, true);
    assert.equal(fields.number.error, '');
    assert.equal(submit.disabled, true);
    await new Promise(setImmediate);
    assert.equal(fields.confirmed.disabled, false);
    assert.equal(fields.original.files[0].name, 'original.pdf');
    assert.match(ui['[data-check]'].textContent, /№0000000004/);
    agree();
    assert.equal(submit.disabled, false);
    assert.deepEqual(calls, ['/check-number?number=0000000002', '/check-number?number=0000000003']);
});

test('only a higher number announces the new sequence, including the final ten-digit number', () => {
    const { ui, set } = open();
    set('invoiceDate', '2026-03-10');
    set('number', '0000000010');
    assert.match(ui['[data-check]'].textContent, /№0000000011/);
    set('number', '0000000001');
    assert.match(ui['[data-check]'].textContent, /Сумата съвпада/);
    set('number', '9999999999');
    assert.match(ui['[data-check]'].textContent, /изчерпи номерацията/);
});

test('a late availability response cannot override a newer number or reset its confirmation', async () => {
    const pending = new Map();
    const { set, attach, fields, agree, submit } = open(url => new Promise(resolve =>
        pending.set(url.split('=')[1], available => resolve({ ok: true, json: async () => ({ available }) }))));
    set('invoiceDate', '2026-03-10');
    attach();
    set('number', '0000000002');
    set('number', '9999999999');
    pending.get('9999999999')(true);
    await new Promise(setImmediate);
    agree();
    pending.get('0000000002')(false);
    await new Promise(setImmediate);
    assert.equal(fields.number.error, '');
    assert.equal(submit.disabled, false);
    set('number', '0000000001');
    assert.equal(fields.confirmed.checked, false);
    assert.equal(submit.disabled, true);
});

test('the local preview URL is revoked on replacement and navigation, and restored forms require new consent', () => {
    const { set, attach, agree, ui, window, revoked, submit } = open();
    set('number', '0000000003');
    set('invoiceDate', '2026-03-10');
    attach();
    attach('copy.webp', 5242880, 'image/webp');
    assert.equal(ui['[data-file-preview]'].href, 'blob:1');
    agree();
    assert.equal(submit.disabled, false);
    window.pagehide();
    assert.deepEqual(revoked, ['blob:0', 'blob:1']);
    window.pageshow({ persisted: true });
    assert.equal(ui['[data-file-preview]'].href, 'blob:2');
    assert.equal(submit.disabled, true);
});
