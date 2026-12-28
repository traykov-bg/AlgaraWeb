const { test } = require('node:test');
const assert = require('node:assert/strict');
const { evaluate } = require('../../Algara.Web/wwwroot/js/admin-inventory-excel.js');

const check = (value, fields) => evaluate({ qty: 6, reserved: 2, value, ...fields });

test('counting includes reserved units, blank skips, zero counts', () => {
    assert.equal(check(' ').state, 'skip');
    assert.equal(check('6').state, 'same');
    assert.equal(check('2').difference, -4);
    assert.equal(check('0', { reserved: 0 }).difference, -6);
    assert.equal(check('1').state, 'error');
    assert.equal(check('1000000').difference, 999994);
    assert.equal(check(' 08 ').text, '+2');
});
test('counts must be bounded unsigned integers', () => {
    for (const value of ['-2', '1,5', '12.0', '1e3', '+2', '0x10', '1000001', 'NaN'])
        assert.equal(check(value).state, 'error');
});
test('existing-stock surplus uses the average unless a permitted cost is entered', () => {
    assert.equal(check('7', { canPrice: false }).difference, 1);
    assert.equal(check('7', { canPrice: true, cost: '12,45' }).difference, 1);
    assert.equal(check('7', { canPrice: true, cost: '0' }).state, 'error');
    assert.equal(check('7', { canPrice: false, cost: '12' }).state, 'error');
    assert.equal(check('4', { canPrice: true, cost: '0' }).difference, -2);
});
test('code errors and duplicates are blocking even on empty rows until excluded', () => {
    for (const issue of [{ invalid: 'код' }, { duplicate: true }]) {
        assert.equal(check('', issue).state, 'error');
        assert.equal(check('7', { ...issue, excluded: true }).state, 'skip');
    }
});
test('new stock requires a permitted net cost with at most six fractional digits', () => {
    const row = { qty: 0, reserved: 0, canPrice: true };
    for (const cost of ['0.01', '3,141592', '999999.99'])
        assert.equal(check('1', { ...row, cost }).difference, 1);
    for (const cost of ['0', '0,009999', '1.0000001', '', '1,', '1e2', '999999.991'])
        assert.equal(check('1', { ...row, cost }).state, 'error');
    assert.equal(check('1', { ...row, canPrice: false, cost: '1' }).state, 'error');
    assert.equal(check('0', row).state, 'same');
});
