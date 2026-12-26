const { test } = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const vm = require('node:vm');
const script = fs.readFileSync(require.resolve('../../Algara.Web/wwwroot/js/admin-combined-invoice.js'), 'utf8');

function chooser(data, method = '') {
    const element = props => ({ ...props, addEventListener(event, callback) { this[event] = callback; } });
    const sums = Object.fromEntries(['sales', 'net', 'vat', 'advances', 'total', 'paid', 'due']
        .map(ciSum => [ciSum, { dataset: { ciSum } }]));
    const rows = data.map(({ number, checked = true, disabled, deposit, ...fields }) => {
        const pick = { name: 'receiptNs', checked, disabled };
        const check = deposit ? { name: 'checkedReceiptNs', checked: false } : null;
        return { pick, check, dataset: { search: number, paid: 0, due: 0, advance: 0, advanceNet: 0, ...fields },
            querySelector: key => key === 'strong' ? { textContent: '№' + number } : key.includes('checked') ? check : pick };
    });
    const controls = { '[type="submit"]': {}, '[name="methodN"]': { value: method } };
    for (const key of ['filter', 'clear', 'count', 'empty', 'selected', 'message'])
        controls['[data-ci-' + key + ']'] = element({ value: '' });
    const form = element({ querySelector: key => controls[key],
        querySelectorAll: key => key.includes('row') ? rows : Object.values(sums) });
    const company = element({ form: { requestSubmit() { this.submitted = true; } } });
    vm.runInNewContext(script, { document: { querySelector: key => key === '#ci-company' ? company : form }, Intl });
    return { rows, company, form, submit: controls['[type="submit"]'], method: controls['[name="methodN"]'],
        change: target => form.change({ target }), filter: controls['[data-ci-filter]'], clear: controls['[data-ci-clear]'],
        cents: key => Number(sums[key].textContent.replace(/[^0-9-]/g, '')) };
}

test('switching firms immediately hides the old selection and reloads by firm alone', () => {
    const { company, form } = chooser([]);
    company.value = '7';
    company.change();
    assert.equal(form.hidden, true);
    assert.equal(company.form.submitted, true);
});

test('round the tax basis once across all receipts and retain filtered selections', () => {
    const page = chooser([{ number: '321', sale: 44800, paid: 36800, due: 8000, method: '1' },
        { number: '324', sale: 19000, paid: 7000, due: 12000, method: '1' }]);
    page.filter.value = '№324';
    page.filter.input();
    assert.equal(page.rows[0].hidden, true);
    assert.equal(page.rows[1].hidden, false);
    assert.equal(page.method.value, '1');
    assert.equal(page.submit.disabled, false);
    assert.deepEqual(['net', 'vat', 'total', 'paid', 'due'].map(page.cents), [53167, 10633, 63800, 43800, 20000]);
    page.clear.click();
    assert.equal(page.cents('total'), 0);
    assert.equal(page.rows[0].hidden, false);
    assert.equal(page.submit.disabled, true);
});

test('different methods and an unverified deposit each require an explicit choice', () => {
    const page = chooser([{ number: '20', sale: 60000, method: '1', deposit: true },
        { number: '21', sale: 102000, method: '2', advance: 42000, advanceNet: 35000 }]);
    assert.equal(page.submit.disabled, true);
    assert.equal(page.method.value, '');
    const { check, pick } = page.rows[0];
    check.checked = true;
    page.change(check);
    assert.equal(page.submit.disabled, true);
    page.method.value = '2';
    page.change(page.method);
    assert.equal(page.submit.disabled, false);
    assert.deepEqual(['sales', 'advances', 'net', 'vat', 'total'].map(page.cents), [162000, -42000, 100000, 20000, 120000]);
    pick.checked = false;
    page.change(pick);
    assert.equal(check.checked, false);
    assert.equal(check.disabled, true);
    assert.equal(page.submit.disabled, true);
    pick.checked = true;
    page.change(pick);
    assert.equal(page.method.value, '');
});

test('fully covered total can go to confirmation, blocked rows stay excluded', () => {
    const row = { sale: 12000, method: '2', advance: 12000, advanceNet: 10000 };
    const page = chooser([{ ...row, number: '1' }, { ...row, number: '2' },
        { number: '3', sale: 101, method: '1', disabled: true }], '3');
    assert.equal(page.method.value, '3');
    assert.equal(page.submit.disabled, false);
    assert.equal(page.cents('total'), 0);
    assert.equal(page.cents('sales'), 24000);
});
