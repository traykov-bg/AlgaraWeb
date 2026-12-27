const { test } = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const vm = require('node:vm');
const source = fs.readFileSync(require.resolve('../../Algara.Web/wwwroot/js/admin-supplier-settlements.js'), 'utf8');

function editor(targetDue) {
    const element = props => ({ ...props, addEventListener(name, fn) { this[name] = fn; } });
    const button = {};
    const amount = element({value: '100,00'});
    const form = {dataset: {claim: '170.00'}, querySelector: () => button};
    const target = targetDue && element({selectedOptions: [{dataset: {name: 'Доставка №51', due: targetDue}}]});
    const fields = {form, amount, target, name: {}, due: {}, value: {}, left: {}, claim: {}, error: {}};
    vm.runInNewContext(source, {document: { getElementById: name => fields[name.slice(3)] }, Intl});
    const cents = field => Number(fields[field].textContent.replace(/\D/g, ''));
    return {amount, target, fields, button, cents};
}

test('supplier refund displays remaining claim in cents', () => {
    const page = editor();
    assert.equal(page.button.disabled, false);
    assert.equal(page.cents('claim'), 7000);
    page.amount.value = '169.99';
    page.amount.input();
    assert.equal(page.cents('claim'), 1);
    page.amount.value = '170,00';
    page.amount.input();
    assert.equal(page.cents('claim'), 0);
});

test('rejects invalid amounts before preview', () => {
    const page = editor();
    for (const value of ['0', '0,001', '-5', '170.01', '1e2', '1 5', '']) {
        page.amount.value = value;
        page.amount.input();
        assert.equal(page.button.disabled, true);
        assert.equal(page.fields.error.hidden, false);
        assert.equal(page.fields.claim.textContent, '—');
    }
});

test('offset changes both balances, capped by the smaller source or target', () => {
    const page = editor('84.00');
    assert.equal(page.button.disabled, true);
    page.target.change();
    assert.equal(page.amount.value, '84,00');
    assert.equal(page.cents('claim'), 8600);
    assert.equal(page.cents('left'), 0);
    page.amount.value = '12,66';
    page.amount.input();
    assert.equal(page.cents('claim'), 15734);
    assert.equal(page.cents('left'), 7134);
    page.target.selectedOptions = [{dataset: {name: 'Разходна фактура №51', due: '205.50'}}];
    page.target.change();
    assert.equal(page.amount.value, '170,00');
    assert.equal(page.cents('left'), 3550);
    assert.equal(page.fields.name.textContent, 'Разходна фактура №51');
    page.target.selectedOptions = [{dataset: {}}];
    page.target.change();
    assert.equal(page.button.disabled, true);
});
