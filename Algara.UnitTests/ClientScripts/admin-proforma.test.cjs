const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const vm = require('node:vm');
const script = fs.readFileSync(require.resolve('../../Algara.Web/wwwroot/js/admin-standalone.js'), 'utf8');
const { proformaSummary } = require('../../Algara.Web/wwwroot/js/admin-standalone.js');

test('only the full proforma credits the paid amount against the displayed total', () => {
    assert.deepEqual(proformaSummary('Full', 120000, 36000), { net: 100000, vat: 20000, applied: 36000, requested: 84000 });
    assert.deepEqual(proformaSummary('Balance', 84000, 36000), { net: 70000, vat: 14000, applied: 0, requested: 84000 });
    assert.deepEqual(proformaSummary('Deposit', 7600, 5000), { net: 6333, vat: 1267, applied: 0, requested: 7600 });
});

test('one-cent balance and discounted deposit keep net plus VAT equal to the requested amount', () => {
    for (const amount of [1, 2, 3, 5, 6, 1995, 7601]) {
        const { net, vat, requested } = proformaSummary('Deposit', amount, 5000);
        assert.equal(net + vat, amount);
        assert.equal(requested, amount);
    }
});

function editor({ standalone = false, paid = 5000, confirmed = false } = {}) {
    function node() {
        const listeners = {};
        return {
            value: '', dataset: {}, hidden: false,
            addEventListener(type, fn) { (listeners[type] ??= []).push(fn); },
            fire(type) { for (const fn of listeners[type] || []) fn(); },
            getAttribute() { return 'matches'; },
            remove() { this.removed = true; }
        };
    }
    const fields = {}, win = node(), preview = node(), issue = node();
    for (const key of ['proforma', 'net', 'vat', 'total', 'standalone-error', 'proforma-source'])
        fields[key] = node();
    const form = fields['standalone-editor'] = node();
    form.elements = { RecipientN: { value: '81' }, MethodN: { value: '2' }, DueOn: { validity: { valid: true } } };
    form.querySelector = () => preview;
    let selected;
    if (standalone) {
        for (const key of ['customer-query', 'product-query', 'selected-customer', 'custom-service', 'invoice-lines', 'standalone-empty'])
            fields[key] = node();
        fields['invoice-lines'].dataset.initial = '[]';
    } else {
        for (const key of ['proforma-explanation', 'proforma-gross', 'proforma-paid', 'proforma-order']) fields[key] = node();
        fields['proforma-order'].dataset = { paid: String(paid), balance: String(42000 - paid), proformaOrder: '586' };
        selected = paid >= 42000 ? null : { value: 'Full', dataset: { amount: '42000' } };
        fields['proforma-order'].querySelector = () => selected;
    }
    if (confirmed) {
        const confirmation = fields['standalone-confirm'] = node();
        confirmation.elements = { confirmed: node() };
        confirmation.querySelector = () => issue;
        fields['standalone-edit'] = node();
        fields['sale-preview'] = node();
        fields['proforma-source'].hidden = form.hidden = true;
        win.scrollTo = () => {};
    }
    vm.runInNewContext(script, {
        document: { ...node(), createElement: node, getElementById: node, querySelector: key => fields[key.slice(6, -1)] },
        window: win
    });
    return { fields, form, preview, issue, win, pick(kind, amount) {
        selected = { value: kind, dataset: { amount: String(amount) } };
        form.fire('change');
    } };
}
const amount = node => node.textContent.replace(/\s/g, '');

test('order amount picker shows the original total and credit only for the full order', () => {
    const { fields, pick, preview } = editor();
    assert.equal(preview.disabled, false);
    assert.equal(amount(fields.total), '370,00€');
    assert.equal(amount(fields.net), '350,00€');
    assert.equal(fields['proforma-paid'].hidden, false);
    pick('Deposit', 7600);
    assert.equal(amount(fields.total), '76,00€');
    assert.equal(amount(fields.vat), '12,67€');
    assert.match(fields['proforma-explanation'].textContent, /Капаро по поръчка №586/);
    assert.equal(fields['proforma-paid'].hidden, true);
    pick('Balance', 37000);
    assert.equal(amount(fields.total), '370,00€');
    assert.match(fields['proforma-explanation'].textContent, /Остатък по поръчка №586/);
    assert.equal(fields['proforma-gross'].hidden, true);
});

test('paid orders and inactive recipients cannot submit a proforma preview', () => {
    const paid = editor({ paid: 42000 });
    assert.equal(paid.preview.disabled, true);
    assert.match(paid.fields['standalone-error'].textContent, /платена изцяло/);
    const { form, preview } = editor();
    form.elements.RecipientN.value = '';
    form.fire('change');
    assert.equal(preview.disabled, true);
});

test('validity and payment method must be selected before previewing an order', () => {
    const { form, preview } = editor();
    form.elements.DueOn.validity.valid = false;
    form.fire('input');
    assert.equal(preview.disabled, true);
    form.elements.DueOn.validity.valid = true;
    form.elements.MethodN.value = '';
    form.fire('change');
    assert.equal(preview.disabled, true);
    form.elements.MethodN.value = '3';
    form.fire('change');
    assert.equal(preview.disabled, false);
});

test('empty standalone proforma waits for items and uses its own payment instructions', () => {
    const { fields, preview } = editor({ standalone: true });
    assert.equal(preview.disabled, true);
    assert.equal(fields['standalone-empty'].hidden, false);
    assert.equal(amount(fields.total), '0,00€');
});

test('editing discards the reviewed paper and restores the order selector, revisiting clears confirmation', () => {
    const { fields, form, win, issue } = editor({ confirmed: true });
    const check = fields['standalone-confirm'].elements.confirmed;
    check.checked = true;
    check.fire('change');
    assert.equal(issue.disabled, false);
    win.fire('pageshow');
    assert.equal(check.checked, false);
    assert.equal(issue.disabled, true);
    fields['standalone-edit'].fire('click');
    assert.equal(fields['sale-preview'].removed, true);
    assert.equal(fields['proforma-source'].hidden, false);
    assert.equal(form.hidden, false);
});
