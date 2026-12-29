const test = require('node:test');
const assert = require('node:assert/strict');
const { preview } = require('../../Algara.Web/wwwroot/js/admin-delivery-timing.js');

test('mixed order preview uses the longer manufacturing duration and a single delivery leg', () => {
    assert.deepEqual(preview('2027-01-11', 30, 15, 5, false, []),
        { total: 35, chair: '2027-02-01', table: '2027-02-22', estimate: '2027-03-01' });
    assert.deepEqual(preview('2027-01-11', 5, 10, 0, false, []),
        { total: 10, chair: '2027-01-25', table: '2027-01-18', estimate: '2027-01-25' });
});

test('Saturday can count, but explicit closures take precedence on both legs', () => {
    assert.equal(preview('2027-01-15', 1, 1, 1, true, []).estimate, '2027-01-18');
    assert.equal(preview('2027-01-15', 1, 1, 1, true, ['2027-01-16', '2027-01-19']).estimate, '2027-01-20');
    assert.equal(preview('2027-01-15', 1, 1, 1, false, []).estimate, '2027-01-19');
});

test('calendar uses civil days through year changes, leap days and DST', () => {
    assert.equal(preview('2026-12-31', 1, 1, 0, false, ['2027-01-01']).estimate, '2027-01-04');
    assert.equal(preview('2028-02-28', 1, 1, 0, false, []).estimate, '2028-02-29');
    assert.equal(preview('2027-03-26', 1, 1, 0, false, []).estimate, '2027-03-29');
});

test('invalid input does not leave a spurious estimate', () => {
    for (const arg of [0, -1, 1.1, 181, Infinity, NaN])
        assert.equal(preview('2027-01-15', arg, 1, 5, false, []), null);
    assert.equal(preview('2027-02-29', 1, 1, 0, false, []), null);
    assert.equal(preview('2027-01-15', 1, 1, 61, false, []), null);
    assert.equal(preview('2027-01-15', 1, 1, 0, true, ['2027-01-35']), null);
});
