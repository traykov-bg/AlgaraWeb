const test = require('node:test');
const assert = require('node:assert/strict');
const { cents, calculate, basis } = require('../../Algara.Web/wwwroot/js/admin-standalone.js');

test('standalone mixed invoice extends discounted cents then adds services', () => {
    const table = calculate('190', '10', '2');
    const install = calculate('78,00', '0', '1');
    assert.deepEqual(table, { unit: 17100, total: 34200 });
    assert.equal(table.total + install.total, 42000);
    assert.equal(basis(42000), 35000);
    assert.equal(basis(42000) - basis(table.total), 6500);
});

test('round the discounted unit before multiplying and total VAT by rate', () => {
    assert.equal(cents(' 1,05 '), 105);
    assert.deepEqual(calculate('19.95', '10', 3), { unit: 1796, total: 5388 });
    assert.equal(basis(3), 3);
    assert.equal(basis(4), 3);
    assert.equal(calculate('0,01', '50', 3).total, 3);
    assert.equal(calculate(0, 0, '1').total, 0);
});

test('standalone editor refuses unsupported precision, exponents, partial counts or invalid percentages', () => {
    for (const price of ['', '1,200.20', '-1', '1e2', '1,123', '1000000.00'])
        assert.equal(calculate(price, 0, '1'), null);
    for (const qty of ['', '-1', '1.2', '2e3', '10000', '0'])
        assert.equal(calculate('1', '0', qty), null);
    for (const percent of ['100.01', '0.001', '-5', '20%'])
        assert.equal(calculate('1', percent, '1'), null);
});
