const test = require('node:test');
const assert = require('node:assert/strict');
const { readFileSync } = require('node:fs');
const { runInNewContext } = require('node:vm');
const script = require.resolve('../../Algara.Web/wwwroot/js/admin-historical-invoice.js');
const { validFile, cents } = require(script);

function node(properties = {}) {
    const listeners = {};
    return {
        ...properties,
        classList: { add() {}, toggle() {} },
        addEventListener(name, callback) { (listeners[name] ??= []).push(callback); },
        fire(name, event = {}) {
            let prevented = false;
            for (const fn of listeners[name] ?? [])
                fn({ ...event, preventDefault() { prevented = true; } });
            return !prevented;
        },
        setAttribute(name, value) { this[name] = value; },
        removeAttribute(name) { delete this[name]; },
        setCustomValidity(value) { this.message = value; },
        focus() { this.focused = true; }
    };
}

function fixture(kind) {
    const note = 'Архив и дневник';
    const defaults = {
        taxDate: '2026-11-07', period: kind === 'external' ? '2026-11' : '2026-12', methodN: '2', note,
        number: '0000000412', invoiceDate: '2026-11-12', amount: '650,00', reason: '', original: ''
    };
    const fields = kind === 'defer' ? ['reason'] : kind === 'attach' ? ['original'] :
        kind === 'issue' ? [] : ['methodN', 'taxDate', 'period', 'note'];
    if (kind === 'external') fields.push('number', 'invoiceDate', 'amount');
    const checks = kind === 'defer' ? [] : ['attach', 'issue'].includes(kind) ? ['confirmed'] : ['proof', 'terms'];
    const elements = {};
    for (const name of [...fields, ...checks]) {
        elements[name] = node({ name, value: defaults[name] ?? 'true', checked: false, files: [],
            min: name === 'period' ? '2026-11' : '2026-11-07',
            max: name === 'period' ? '2026-12' : '2026-12-28' });
    }
    const submit = node(), status = node(), preview = node(), remove = node(), caption = node({ textContent: 'Файл' });
    const tags = { '[type=submit]': submit, '[data-hi-status]': status, '[data-attachment]': node(),
        '[data-file-preview]': preview, '[data-file-name]': caption, '[data-file-remove]': remove };
    const form = node({
        elements, dataset: { cents: '65000' },
        querySelector(selector) { return tags[selector]; },
        querySelectorAll(selector) { return (selector === 'input[type=checkbox]' ? checks : fields).map(name => elements[name]); }
    });
    if (elements.original) Object.defineProperty(elements.original, 'value', {
        set(value) { if (value === '') this.files = []; }
    });
    const window = node(), revoked = [];
    let urls = 0;
    const URL = { createObjectURL() { return 'blob:test-' + ++urls; }, revokeObjectURL(url) { revoked.push(url); } };
    runInNewContext(readFileSync(script, 'utf8'), { window, URL, document: { querySelectorAll: () => [form] } });
    function tick(name, value = true) { elements[name].checked = value; elements[name].fire('change'); }
    function edit(name, value) { elements[name].value = value; elements[name].fire('input'); elements[name].fire('change'); }
    function select(file) { elements.original.files = [file]; elements.original.fire('change'); }
    function approve() { checks.forEach(name => tick(name)); }
    return { ...elements, submit, status, form, tick, edit, approve, preview, caption, select, remove, revoked, window };
}

test('amounts compare as exact cents with comma or decimal point and never round an excess digit', () => {
    for (const text of ['650,00', '650', '0650.0', '650.00']) assert.equal(cents(text), '65000');
    assert.equal(cents('0,01'), '1');
    assert.equal(cents('12345678901234567.02'), '1234567890123456702');
    for (const text of ['', '650.001', '650,0,1', '-1', '+650', '0x11', '6.5e2']) assert.equal(cents(text), null);
});

test('both checks are required and changing any reviewed field clears both', () => {
    const f = fixture('external');
    assert.equal(f.submit.disabled, true);
    assert.equal(f.form.fire('submit'), false);
    f.tick('proof');
    assert.equal(f.submit.disabled, true);
    f.tick('terms');
    assert.equal(f.submit.disabled, false);
    for (const [field, value] of Object.entries({ methodN: '3', taxDate: '2026-11-08', period: '2026-12',
        note: 'Друга проверка', number: '0000000413', invoiceDate: '2026-11-13', amount: '650.00' })) {
        f.edit(field, value);
        assert.equal(f.proof.checked || f.terms.checked, false);
        assert.equal(f.form.fire('submit'), false);
        f.approve();
        assert.equal(f.submit.disabled, false);
    }
    f.note.value = 'Променено без събитие';
    assert.equal(f.form.fire('submit'), false);
    assert.equal(f.proof.checked || f.terms.checked, false);
});

for (const [field, values] of Object.entries({
    taxDate: ['', '2026-11-06', '2026-11-31', '2026-12-29'],
    period: ['', '2026-10', '2027-01', '2026-00', '2026-13', '2026-11-01'],
    note: ['', '  \n\u00a0', 'а'.repeat(401)], methodN: [''],
    number: ['', '412', '0000000000', '000000041a', '00000004123'],
    invoiceDate: ['', '2026-11-06', '2026-11-31', '2026-12-29'],
    amount: ['', '649.99', '650.01', '650.001', '-650']
})) {
    test('invalid ' + field + ' prevents preview even after explicit confirmation', () => {
        const f = fixture('external');
        for (const value of values) {
            f.edit(field, value);
            f.approve();
            assert.equal(f.submit.disabled, true);
            assert.equal(f.form.fire('submit'), false);
            assert.equal(f[field]['aria-invalid'], 'true');
            assert.ok(f.status.textContent.length);
        }
    });
}

test('the external original cannot predate the chosen tax day', () => {
    const f = fixture('external');
    f.edit('taxDate', '2026-11-13');
    f.approve();
    assert.equal(f.submit.disabled, true);
    assert.ok(f.invoiceDate.message);
    f.edit('invoiceDate', '2026-11-13');
    f.approve();
    assert.equal(f.form.fire('submit'), true);
});

test('new project accepts the upper day and note limits and sends only once', () => {
    const f = fixture('new');
    f.edit('taxDate', '2026-12-28');
    f.edit('note', 'я'.repeat(400));
    f.approve();
    assert.equal(f.form.fire('submit'), true);
    assert.equal(f.submit.disabled, true);
    assert.equal(f.form.fire('submit'), false);
    f.window.fire('pageshow', { persisted: true });
    assert.equal(f.proof.checked || f.terms.checked, false);
    assert.equal(f.form.fire('submit'), false);
    f.approve();
    assert.equal(f.form.fire('submit'), true);
});

test('deferral requires only its own reason, never an invoice confirmation', () => {
    const f = fixture('defer');
    for (const value of ['', ' \t \n', 'а'.repeat(401)]) {
        f.edit('reason', value);
        assert.equal(f.form.fire('submit'), false);
    }
    f.edit('reason', 'а'.repeat(400));
    assert.equal(f.form.fire('submit'), true);
    assert.equal(f.form.fire('submit'), false);
});

test('issuing a new invoice requires a separate last confirmation but no attachment', () => {
    const f = fixture('issue');
    assert.equal(f.form.fire('submit'), false);
    f.tick('confirmed');
    f.tick('confirmed', false);
    assert.equal(f.form.fire('submit'), false);
    f.tick('confirmed');
    assert.equal(f.form.fire('submit'), true);
    assert.equal(f.form.fire('submit'), false);
});

const pdf = { name: 'Фактура.PDF', type: 'application/pdf', size: 5 * 1024 * 1024 };
test('accepts supported document formats and rejects empty, mismatched and oversized files', () => {
    assert.equal(validFile(pdf), true);
    for (const ext of ['png', 'jpg', 'jpeg', 'webp'])
        assert.equal(validFile({ name: 'original.' + ext, type: 'image/' + (ext === 'jpg' ? 'jpeg' : ext), size: 20 }), true);
    for (const file of [null, { ...pdf, size: 0 }, { ...pdf, size: pdf.size + 1 },
        { ...pdf, type: 'image/png' }, { ...pdf, name: 'a.pdf.html' }, { ...pdf, type: 'text/html' }])
        assert.equal(validFile(file), false);
});

test('external confirmation binds the chosen file, safely names it, and revokes old previews', () => {
    const f = fixture('attach');
    f.approve();
    assert.equal(f.form.fire('submit'), false);
    f.select({ ...pdf, size: 0 });
    f.approve();
    assert.equal(f.preview.hidden, true);
    assert.equal(f.form.fire('submit'), false);
    f.select({ ...pdf, name: '<пример>.pdf' });
    assert.equal(f.caption.textContent, '<пример>.pdf');
    assert.equal(f.preview.href, 'blob:test-1');
    assert.equal(f.confirmed.checked, false);
    f.approve();
    assert.equal(f.submit.disabled, false);
    f.select(pdf);
    assert.equal(f.confirmed.checked, false);
    assert.deepEqual(f.revoked, ['blob:test-1']);
    f.approve();
    f.remove.fire('click');
    assert.equal(f.form.fire('submit'), false);
    assert.equal(f.confirmed.checked, false);
    assert.equal(f.original.focused, true);
    assert.equal(f.preview.hidden, true);
    assert.equal(f.caption.textContent, 'Файл');
    f.select(pdf);
    f.approve();
    assert.equal(f.form.fire('submit'), true);
    assert.equal(f.form.fire('submit'), false);
    f.window.fire('pagehide');
    assert.equal(f.preview.hidden, true);
    assert.deepEqual(f.revoked, ['blob:test-1', 'blob:test-2', 'blob:test-3']);
});
