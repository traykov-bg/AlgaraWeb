const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const vm = require('node:vm');
const script = fs.readFileSync(require.resolve('../../Algara.Web/wwwroot/js/admin-deposit-review.js'), 'utf8');

function page({ reopen = false, payments = ['5', '8', '9'], order = '59949', other = '64000' } = {}) {
    const nodes = new Map();
    const get = id => {
        if (!nodes.has(id)) nodes.set(id, {
            id, value: '', dataset: {}, validity: { valid: true }, classList: { toggle() {} },
            addEventListener(type, cb) { this[type] = cb; }, showModal() { this.open = true; },
            focus() {}, setAttribute() {}, removeAttribute() {}, querySelectorAll: () => []
        });
        return nodes.get(id);
    };
    const fields = Object.fromEntries(['Note', 'Choices', 'Settlement', 'RefundAmount', 'RefundDate', 'Confirmed']
        .map(name => [name, get(name)]));
    if (reopen) fields.Reopen = { value: 'true' };
    Object.assign(fields.RefundDate, { min: '2026-12-01', max: '2026-12-26' });
    const issue = get('dr-invalid'), preview = get('dr-preview'), form = get('dr-form'), dialog = get('dr-confirm');
    const root = { querySelector: get, querySelectorAll: selector => [get(selector)] };
    Object.assign(form, { elements: fields, closest: () => root, dataset: { orderCents: order, otherCents: other } });
    dialog.querySelector = () => get('submit');
    const options = ['error', 'refund'].map(value => ({ value }));
    const rows = payments.map(payment => ({ dataset: { payment, cents: '10000' } }));
    get('dr-common').querySelectorAll = () => options;
    get('dr-split').querySelectorAll = () => rows;
    vm.runInNewContext(script, {
        document: { getElementById: id => reopen && ['dr-common', 'dr-split', 'dr-separate'].includes(id) ? null : get(id) }
    });
    function group(kind) {
        for (const option of options) option.checked = option.value === kind;
        get('dr-common').change();
    }
    function split(on) {
        get('dr-separate').checked = on;
        get('dr-separate').change();
    }
    function choose(...kinds) {
        rows.forEach((row, i) => row.value = kinds[i]);
        get('dr-split').change();
    }
    function prepare(refund = '') {
        fields.Note.value = 'Сверено';
        if (!get('dr-error').disabled) fields.Settlement.value = 'Протокол 34';
        if (refund) {
            fields.RefundAmount.value = refund;
            fields.RefundDate.value = '2026-12-05';
        }
    }
    const approve = () => { fields.Confirmed.checked = true; fields.Confirmed.change(); };
    const submit = () => {
        let blocked = false;
        form.submit({ preventDefault() { blocked = true; } });
        return !blocked;
    };
    const text = name => get('[data-' + name + ']').textContent?.replace(/\s+/gu, '');
    return { fields, get, dialog, preview, issue, group, split, choose, prepare, approve, submit, text };
}

test('deposit review starts unclassified and cannot be submitted without review', () => {
    const p = page();
    assert.equal(p.preview.disabled, true);
    assert.equal(p.text('total'), '—');
    assert.equal(p.fields.Choices.value, '');
    assert.equal(p.submit(), false);
    p.split(true);
    p.choose('error', '', 'refund');
    assert.equal(p.preview.disabled, true);
    assert.equal(p.get('dr-evidence').hidden, true);
});

for (let mask = 0; mask < 8; ++mask) {
    const ids = ['5', '8', '9007199254740993'];
    const kinds = ids.map((_, i) => mask & (1 << i) ? 'refund' : 'error');
    test('deposit review projects the default selection and posts exact source IDs for ' + kinds.join(', '), () => {
        const p = page({ payments: ids });
        if (mask === 0 || mask === 7) p.group(kinds[0]);
        else { p.split(true); p.choose(...kinds); }
        const refunds = kinds.filter(k => k === 'refund').length;
        assert.equal(p.text('total'), (1239 - refunds * 100) + ',49€');
        assert.equal(p.text('order'), (599 - refunds * 100) + ',49€');
        assert.equal(p.get('dr-error').disabled, refunds === 3);
        assert.equal(p.get('dr-refund').disabled, refunds === 0);
        assert.deepEqual(JSON.parse(p.fields.Choices.value), ids.map((paymentN, i) => ({ paymentN, kind: kinds[i] })));
        p.prepare(refunds ? refunds * 100 + ',00' : '');
        p.preview.click();
        assert.equal(p.dialog.open, true);
        assert.equal(p.submit(), false);
        p.approve();
        assert.equal(p.submit(), true);
        assert.equal(p.submit(), false);
    });
}

test('deposit review keeps common classifications on expansion but invalidates evidence after any reclassification', () => {
    const p = page();
    p.group('refund');
    p.prepare('300');
    p.split(true);
    assert.equal(p.fields.RefundAmount.value, '300');
    p.choose('refund', 'error', 'refund');
    assert.equal(p.fields.Note.value, '');
    assert.equal(p.fields.RefundDate.value, '');
    p.prepare('200');
    p.choose('error', 'refund', 'refund');
    assert.equal(p.fields.Settlement.value, '');
    p.split(false);
    assert.equal(p.preview.disabled, true);
    assert.equal(p.fields.Choices.value, '');
});

test('deposit review requires settlement details and a written reason and does not render the input as HTML', () => {
    const p = page();
    p.group('error');
    p.fields.Settlement.value = '  ';
    p.preview.click();
    assert.match(p.issue.textContent, /счетоводството/);
    p.fields.Settlement.value = 'Протокол';
    p.fields.Note.value = '\n ';
    p.preview.click();
    assert.match(p.issue.textContent, /обосновка/);
    p.fields.Note.value = '<описание>';
    p.preview.click();
    assert.equal(p.text('note'), '<описание>');
    p.approve();
    p.fields.Note.value = 'Промяна';
    assert.equal(p.submit(), false);
    p.dialog.open = false;
    p.preview.click();
    assert.equal(p.fields.Confirmed.checked, false);
});

test('deposit review requires the whole selected refund within the allowed dates', () => {
    const p = page({ payments: ['44'], order: '0', other: '0' });
    p.group('refund');
    p.prepare('100');
    assert.equal(p.text('total'), '−100,00€');
    for (const value of ['99,99', '100.01', '100.000', '-100', '100e0', '', '0']) {
        p.fields.RefundAmount.value = value;
        p.preview.click();
        assert.match(p.issue.textContent, /точната сума/);
        assert.ok(!p.dialog.open);
    }
    p.fields.RefundAmount.value = '100.00';
    for (const date of ['', '2026-11-30', '2026-12-27']) {
        p.fields.RefundDate.value = date;
        p.preview.click();
        assert.match(p.issue.textContent, /дата/);
        assert.ok(!p.dialog.open);
    }
    p.fields.RefundDate.value = '2026-12-26';
    p.preview.click();
    assert.equal(p.text('date'), '26.12.2026г.');
});

test('reopening a decision requires an explicit confirmation, with no new classification', () => {
    const p = page({ reopen: true });
    assert.equal(p.submit(), false);
    p.preview.click();
    assert.equal(p.dialog.open, true);
    assert.equal(p.submit(), false);
    p.approve();
    assert.equal(p.submit(), true);
});
