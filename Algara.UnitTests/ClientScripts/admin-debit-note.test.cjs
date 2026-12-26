const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const vm = require('node:vm');
const script = require.resolve('../../Algara.Web/wwwroot/js/admin-debit-note.js');
const { cents, increase, summary, repeatedService } = require(script);

test('prices in Bulgarian or invariant format allow cents and reject malformed amounts', () => {
    assert.equal(cents(' 1,2 '), 120);
    assert.equal(cents('0.01'), 1);
    assert.equal(cents('9999999,99'), 999999999);
    for (const value of ['10000000', '1e2', '1.000', '-5', '12 000', '0', ''])
        assert.equal(cents(value), 0);
});

test('one debit note increases two lines and adds a service to the selected order only', () => {
    const changes = [increase('230', 2, 40000), increase('60', 1, 5000), cents('50')];
    assert.deepEqual(summary(changes, 45000, 0), { total: 12000, net: 10000, vat: 2000, after: 12000, valid: true });
    assert.equal(summary(changes, 45000, 7500).after, 19500);
});

test('the previous gross amount survives an uneven value credit and a subsequent increase', () => {
    assert.equal(increase('33,33', 3, 10000), 0);
    assert.equal(increase('33,34', 3, 10000), 2);
    assert.equal(increase('33,35', 3, 10002), 3);
    assert.equal(increase('9999', 0, 0), 0);
});

test('VAT is rounded once per debit note and signed balances are preserved', () => {
    assert.deepEqual(summary([1, 2, 1], 12000, -60), { total: 4, net: 3, vat: 1, after: -56, valid: true });
    assert.equal(summary([3], 500, 0).net, 3);
});

test('no preview without a positive increase for every row, at most 100 rows and an in-range result', () => {
    for (const changes of [[], [0], [100, 0], Array(101).fill(1)])
        assert.equal(summary(changes, 12000, 0).valid, false);
    assert.equal(summary(Array(100).fill(1), 12000, 0).valid, true);
    assert.equal(summary([1], 99999999899, 0).valid, true);
    assert.equal(summary([2], 99999999899, 0).valid, false);
});

test('a repeated service warning is scoped to the current draft and its own history', () => {
    assert.equal(repeatedService([' Монтаж  на място '], ['монтаж на място']), true);
    assert.equal(repeatedService(['Транспорт', 'транспорт'], []), true);
    assert.equal(repeatedService(['', '', 'Монтаж'], ['Транспорт', 'Транспорт']), false);
});

function control(attrs = {}) {
    const listeners = {};
    return {
        value: '', dataset: {}, disabled: false, ...attrs,
        addEventListener(type, fn) { (listeners[type] ??= []).push(fn); },
        fire(type, event) { for (const fn of listeners[type] || []) fn(event); },
        remove() { this.removed = true; },
        setAttribute(name, value) { this[name] = value; },
        removeAttribute(name) { delete this[name]; }
    };
}

function load(fields) {
    const window = control({ scrollTo() {} });
    const document = { querySelectorAll: () => [], querySelector: key => fields[key] };
    vm.runInNewContext(fs.readFileSync(script, 'utf8'), { document, window });
    return window;
}

test('reindexing skips unchecked rows and leaves the service valid, clearing resets prices', () => {
    const preview = control(), mark = control(), source = control();
    const price = control({ dataset: { initial: '200,00' } });
    const row = control({ dataset: { amount: '40000', quantity: '2' } });
    const line = { '[data-price]': price, '[data-mark]': mark, '[data-id]': source, '[data-diff]': control() };
    row.querySelector = key => line[key];
    const name = control({ value: 'Монтаж' }), cost = control({ value: '20' });
    const service = { querySelector: key => key === '[data-name]' ? name : cost };
    const services = control({ querySelectorAll: () => [service], replaceChildren() { this.querySelectorAll = () => []; } });
    const fields = { '[data-services]': services, 'button[type="submit"]': preview };
    const form = control({
        dataset: { previous: '["Монтаж"]', current: '40000', due: '0' },
        elements: { TaxDate: { validity: { valid: true } }, Reason: control(), MethodN: { value: '2' } },
        querySelectorAll: () => [row],
        querySelector: key => fields[key] ??= control()
    });
    load({ '[data-debit-form]': form });
    assert.equal(preview.disabled, true);
    assert.equal(fields['[data-duplicate]'].hidden, false);
    assert.equal(name.name, 'Lines[0].Name');
    assert.equal(source.disabled, true);

    form.elements.Reason.value = 'Промяна в цената';
    mark.checked = true;
    form.fire('input');
    assert.equal(preview.disabled, true);
    price.value = '230';
    form.fire('input');
    assert.equal(preview.disabled, false);
    assert.equal(source.name, 'Lines[0].SourceInvoiceItemN');
    assert.equal(price.name, 'Lines[0].Price');
    assert.equal(name.name, 'Lines[1].Name');
    assert.equal(cost.name, 'Lines[1].Price');
    assert.equal(fields['[data-after]'].textContent, '80,00 €');

    mark.checked = false;
    form.fire('input');
    assert.equal(name.name, 'Lines[0].Name');
    assert.equal(price.disabled, true);
    assert.equal(price.value, '200,00');
    fields['[data-clear]'].fire('click');
    assert.equal(fields['[data-duplicate]'].hidden, true);
    assert.equal(preview.disabled, true);
});

test('returning to the preview clears confirmation and editing discards the frozen preview', () => {
    const confirmed = control({ checked: true }), submit = control();
    const edit = control(), preview = control(), editor = control({ hidden: true });
    const form = control({ elements: { confirmed }, querySelector: () => submit });
    const window = load({
        '[data-debit-confirm]': form, '[data-debit-edit]': edit, '[data-sale-preview]': preview,
        '[data-debit-editor]': editor, '[data-debit-heading]': control()
    });
    assert.equal(confirmed.checked, false);
    assert.equal(submit.disabled, true);
    confirmed.checked = true;
    confirmed.fire('change');
    assert.equal(submit.disabled, false);
    form.fire('submit');
    assert.equal(submit.disabled, true);
    window.fire('pageshow');
    assert.equal(confirmed.checked, false);
    edit.fire('click');
    assert.equal(preview.removed, true);
    assert.equal(editor.hidden, false);
});
