const { test } = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const vm = require('node:vm');
const source = fs.readFileSync(require.resolve('../../Algara.Web/wwwroot/js/admin-supplier-invoices.js'), 'utf8');

const element = props => ({ ...props, addEventListener(name, fn) { this[name] = fn; }, focus() { this.focused = true; } });
const render = (controls, window = {}) => vm.runInNewContext(source, {
    document: { querySelector: key => controls[key] }, window, Intl
});
const goods = (qty, remaining, net, vat) => ({ value: String(qty), dataset: { remaining, net, vat } });

function editor(mode, entries, gross) {
    const rows = [];
    function row({ value, dataset = {}, rate = '20' }) {
        const input = (field, value) => element({
            tagName: field === 'Rate' ? 'SELECT' : 'INPUT', value,
            name: 'Input.Rows[0].' + field, id: 'Input_Rows_0__' + field,
            classList: { remove() {} }, removeAttribute() {}
        });
        const fields = [input('Name', 'Транспорт'), input('Net', value), input('Rate', rate)];
        const label = { htmlFor: fields[0].id };
        const remove = { closest: key => key === '[data-si-remove]' ? remove : item };
        const controls = { input: fields[0], '[data-si-value]': fields[1], '[data-si-rate]': fields[2],
            '[data-si-ordinal]': {}, '[data-si-remove]': remove };
        const item = {
            dataset, fields, label, button: remove,
            querySelector: key => controls[key],
            querySelectorAll: key => key.includes('label') ? [...fields, label] : fields,
            cloneNode: () => row({ value, rate }),
            remove: () => rows.splice(rows.indexOf(item), 1)
        };
        return item;
    }
    rows.push(...entries.map(row));
    const list = element({ querySelector: () => rows[0], querySelectorAll: () => rows, append: r => rows.push(r) });
    const controls = {
        '[data-si-review]': {}, '[data-si-match]': { classList: { toggle() {} } },
        '[data-si-totals]': { hidden: true }, '[data-si-net]': {}, '[data-si-vat]': {}, '[data-si-gross]': {},
        '[data-si-expenses]': list, '[data-si-add]': element(), '[name="Input.Gross"]': { value: gross }
    };
    const form = element({ dataset: { mode }, querySelector: key => controls[key],
        querySelectorAll: key => key.includes('inputmode') ? [controls['[name="Input.Gross"]'], ...rows.map(r => r.fields[1])] : rows });
    render({ '[data-si-editor]': form });
    return { form, rows, list, add: controls['[data-si-add]'], submit: controls['[data-si-review]'],
        gross: controls['[name="Input.Gross"]'], message: controls['[data-si-match]'],
        amounts: () => ['net','vat','gross'].map(k => Number(controls['[data-si-' + k + ']'].textContent.replace(/[^\d-]/g, ''))) };
}

test('loaded quantities stay selected until the operator changes them, including a manual zero', () => {
    const view = editor('goods', [goods(4, 4, 30000, 6000), goods(2, 2, 4000, 800)], '408,00');
    assert.deepEqual(view.amounts(), [34000, 6800, 40800]);
    assert.equal(view.submit.disabled, false);
    view.rows[0].fields[1].value = '2';
    view.rows[1].fields[1].value = '0';
    view.gross.value = '180.00';
    view.form.input();
    assert.deepEqual(view.amounts(), [15000, 3000, 18000]);
    assert.equal(view.submit.disabled, false);
    view.form.submit({ currentTarget: view.form });
    assert.equal(view.gross.value, '180,00');
});

test('round the remaining net and gross separately and consume the last cent', () => {
    const amounts = (qty, left, net, vat) => editor('goods', [goods(qty, left, net, vat)], '').amounts();
    assert.deepEqual(amounts(1, 3, 1000, 200), [333, 67, 400]);
    assert.deepEqual(amounts(1, 2, 667, 133), [334, 66, 400]);
    assert.deepEqual(amounts(1, 1, 333, 67), [333, 67, 400]);
});

test('blank, fractional, negative and excessive quantities block review', () => {
    for (const qty of ['', '-1', '1.5', '0', '4', '2e0'])
        assert.ok(editor('goods', [goods(qty, 3, 300, 60)], '3,60').submit.disabled);
});

test('one-cent mismatches and invalid original amounts block review', () => {
    const view = editor('goods', [goods(1, 1, 100, 20)], '1,21');
    assert.match(view.message.textContent, /0,01/);
    for (const amount of ['1,19', '1,21', '-1.20', '1.200', '1e2', '']) {
        view.gross.value = amount;
        view.form.input();
        assert.equal(view.submit.disabled, true);
    }
});

test('credit takes VAT from the remaining row and cannot exceed its value', () => {
    const line = { value: '3,34', dataset: { net: 334, vat: 66 } };
    const view = editor('credit', [line, { value: '' }], '4,00');
    assert.deepEqual(view.amounts(), [-334, -66, -400]);
    assert.equal(view.submit.disabled, false);
    view.rows[0].fields[1].value = '3,35';
    view.form.change();
    assert.equal(view.submit.disabled, true);
});

test('debit and mixed expense lines charge VAT only at their own rate', () => {
    const goods = editor('debit', [{ value: '10', dataset: { rate: '20' } }, { value: '0' }], '12');
    assert.deepEqual(goods.amounts(), [1000, 200, 1200]);
    const costs = editor('expense', [{ value: '10.05' }, { value: '1,11', rate: '0' }], '13,17');
    assert.deepEqual(costs.amounts(), [1116, 201, 1317]);
    assert.equal(costs.submit.disabled, false);
});

test('adding and removing expense rows keeps contiguous MVC names and associated labels', () => {
    const { rows, list, add, submit, form } = editor('expense', [{ value: '10', rate: '0' }], '10');
    assert.equal(rows[0].button.hidden, true);
    add.click();
    assert.deepEqual(rows[1].fields.map(f => f.value), ['', '', '20']);
    assert.equal(rows[1].fields[0].focused, true);
    assert.equal(rows[1].label.htmlFor, 'Input_Rows_1__Name');
    assert.equal(submit.disabled, true);
    rows[1].fields[1].value = '2,5';
    form.change();
    list.click({ target: rows[0].button });
    assert.equal(rows[0].fields[1].name, 'Input.Rows[0].Net');
    assert.equal(rows[0].label.htmlFor, rows[0].fields[0].id);
    assert.equal(rows[0].fields[1].value, '2,5');
    assert.equal(rows[0].button.hidden, true);
    for (let i = 0; i < 105; i++) add.click();
    assert.equal(rows.length, 100);
    assert.equal(add.disabled, true);
});

test('confirmation requires a fresh check and cannot be submitted twice', () => {
    const save = {}, confirmed = element(), window = element();
    const confirmation = element({ elements: { confirmed }, querySelector: () => save });
    render({ '[data-si-confirm]': confirmation }, window);
    assert.equal(save.disabled, true);
    confirmed.checked = true;
    confirmed.change();
    assert.equal(save.disabled, false);
    let blocked = 0;
    for (let i = 0; i < 2; i++) confirmation.submit({ preventDefault() { blocked++; } });
    assert.equal(blocked, 1);
    window.pageshow();
    assert.equal(confirmed.checked, false);
    assert.equal(save.disabled, true);
});
