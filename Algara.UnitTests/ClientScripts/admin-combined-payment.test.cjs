const test = require('node:test');
const assert = require('node:assert/strict');
const { preview } = require('../../Algara.Web/wwwroot/js/admin-combined-payment.js');

const orders = [{ n: 579, due: 0 }, { n: 580, due: 8000 }, { n: 583, due: 12000 }];

test('one payment covers the older unpaid order first and leaves the remainder on the next', () => {
    assert.deepEqual(preview('150,00', orders), {
        parts: [{ order: orders[1], share: 8000 }, { order: orders[2], share: 7000 }], due: 5000
    });
    assert.equal(preview('200', orders).due, 0);
    assert.deepEqual(preview('80', orders).parts, [{ order: orders[1], share: 8000 }]);
    assert.deepEqual(preview('80.01', orders).parts.at(-1), { order: orders[2], share: 1 });
});

test('reject invalid amounts and any excess without partial recording', () => {
    for (const value of ['0', '', '-1', '+1', '1e2', '.2', '1,001', '200,01', '1000000000'])
        assert.equal(preview(value, orders), null);
    assert.equal(preview('1', []), null);
    assert.equal(preview('0,01', [{ due: 1 }]).due, 0);
});
