const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');

function screen(qty1, qty2, due=0, limit=4) {
    const row = (n, billed) => {
        const input = { value: String(n), setAttribute() {} }, output = {};
        return { input, output, dataset: { qty:'2', limit:String(limit), stock:'91', gross:'18000', billed },
            querySelector: k => k === '[data-sr-input]' ? input : output };
    };
    const rows = [row(qty1, '0'), row(qty2, '1')];
    const fields = {}, submit = {};
    if (due !== null) fields['[data-sr-balance]'] = { dataset: { due: String(due) } };
    let refresh;
    const form = {
        dataset: { unbilled: '2' },
        querySelectorAll: () => rows,
        querySelector: s => s.startsWith('button') ? submit : s === '[data-sr-balance]' ? fields[s] : fields[s] ??= {},
        addEventListener(k, fn) { if (k === 'input') refresh = fn; }
    };
    const code = fs.readFileSync(path.resolve(__dirname, '../../Algara.Web/wwwroot/js/admin-supplier-returns.js'),'utf8');
    vm.runInNewContext(code, { document: {querySelector:()=>form}, window:{addEventListener(){}} });
    return { rows, submit, refresh, fields, get: k => fields['[data-sr-' + k + ']'].textContent };
}

test('A mixed return distinguishes total credit and the one invoice note', () => {
    const x = screen(2, 1);
    assert.equal(x.get('balance'), '270,00 €');
    assert.equal(x.get('note'), '90,00 €');
    assert.equal(x.get('left'), '0 бр.');
    assert.equal(x.get('label'), 'За получаване');
    assert.equal(x.submit.disabled, false);
});
test('The summary works without any access to payment information', () => {
    const x = screen(1, 1, null);
    assert.equal(x.submit.disabled, false);
    assert.equal(x.get('total'), '180,00 €');
    assert.equal(x.get('note'), '90,00 €');
    assert.equal(x.fields['[data-sr-balance]'], undefined);
    assert.equal(x.fields['[data-sr-label]'], undefined);
});
test('Free stock is shared across invoice lines', () => {
    const x = screen(2, 2, 0, 3);
    assert.equal(x.submit.disabled, true);
    assert.equal(x.get('balance'), '—');
    x.rows[1].input.value='1';
    x.refresh();
    assert.equal(x.submit.disabled, false);
});
test('An unpaid delivery keeps its payable and rounds from the remaining cents', () => {
    const x = screen(2, 0, 26000);
    assert.equal(x.get('label'), 'За плащане');
    assert.equal(x.get('balance'), '80,00 €');
    x.rows[0].dataset.gross='17999';
    x.rows[0].input.value='1';
    x.refresh();
    assert.equal(x.get('total'), '90,00 €');
    assert.equal(x.get('left'), '1 бр.');
});
test('Invalid and empty quantities cannot be confirmed', () => {
    for(const n of [0,'',-1,1.5,3,'1e1']) assert.equal(screen(n,0).submit.disabled,true);
});
