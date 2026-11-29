const assert = require('node:assert/strict');
const test = require('node:test');
const editor = require('../../Algara.Web/wwwroot/js/order-editing.js');

test('draft sums repeated service rows and delivery exactly once', () => {
    assert.equal(editor.total([
        { price: '400', quantity: 2, service: false },
        { price: '100,10', quantity: 1, service: true },
        { price: '79.90', quantity: 1, service: true }
    ], '20'), 100000);
});

test('free service remains a valid line', () => {
    assert.equal(editor.total([{ price: '0', quantity: 1, service: true }], '0'), 0);
});

test('unfinished and malformed money does not become a misleading zero total', () => {
    for (const price of ['', '-1', '1e2', '1,000.00', '1.005', '9999999990']) {
        assert.equal(editor.total([{ price, quantity: 1, service: true }], '0'), null);
    }
    assert.equal(editor.total([{ price: '10', quantity: 1, service: false }], ''), null);
});

test('invalid goods quantities and multiplied service lines do not get a valid total', () => {
    for (const quantity of [0, 100, 1.5]) assert.equal(editor.total([{ price: '10', quantity, service: false }], '0'), null);
    assert.equal(editor.total([{ price: '10', quantity: 2, service: true }], '0'), null);
});

test('integer-cent arithmetic avoids floating-point artifacts', () => {
    assert.equal(editor.total([{ price: '0.10', quantity: 3, service: false }, { price: '0.20', quantity: 1, service: true }], '0.10'), 60);
});
