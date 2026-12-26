'use strict';
const test = require('node:test');
const assert = require('node:assert/strict');
const { preview } = require('../../Algara.Web/wwwroot/js/admin-standalone-payment.js');

test('partial and full payments preview invoice balances in exact cents', () => {
    assert.equal(preview(' 120,00 ', 42000), 30000);
    assert.equal(preview('300.00', 30000), 0);
    assert.equal(preview('0,01', 1), 0);
    assert.equal(preview('3.9', 400), 10);
    assert.equal(preview('420.01', 42000), -1);
    assert.equal(preview('999999999', 99999999901), 1);
});

test('standalone payment amounts reject zero, extra decimals and invalid balances', () => {
    for (const value of ['0', '0,00', '-15', '100.000', '0.001', '5.', '2e3', '3 000', '1000000000', '']) {
        assert.equal(preview(value, 42000), null);
    }
    for (const due of [0, -1, 0.1, NaN, Number.MAX_SAFE_INTEGER + 1]) {
        assert.equal(preview('12', due), null);
    }
});
