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

test('split preserves goods, services and payments in cents before delivery', () => {
    const goods = [{ price: '100.33', ordered: 3, ready: 2, units: '2' }, { price: '0.01', ordered: 1, ready: 0, units: '0' }];
    const services = [{ price: '19.99', amount: '2,45' }, { price: '0.01', amount: '0.01' }];
    const totals = editor.split(goods, services, { paid: '170.27', amount: '150.18' });
    assert.deepEqual(totals, { separated: 20312, remaining: 11788, separatedPaid: 15018, remainingPaid: 2009 });
    assert.deepEqual(editor.split(goods, services), { separated: 20312, remaining: 11788 });
});

test('split rejects unavailable goods and requires both orders to have items', () => {
    const row = { ordered: 2, ready: 1, price: '12.34' };
    for (const units of ['', '2', '1.5', '-1']) assert.equal(editor.split([{ ...row, units }], []).error, 'quantity');
    for (const units of ['0', '2']) assert.equal(editor.split([{ ...row, ready: 2, units }], []).error, 'empty');
});

test('split rejects excess or malformed allocations and zero price is limited to services', () => {
    const goods = [{ ordered: 2, ready: 1, units: '1', price: '12.34' }];
    for (const amount of ['5,01', '-0.01', '0.111', '', '1e0']) {
        assert.equal(editor.split(goods, [{ price: '5.00', amount }]).error, 'service');
        assert.equal(editor.split(goods, [], { paid: '5.00', amount }).error, 'payment');
    }
    assert.equal(editor.total([{ price: '0', quantity: 1, service: false }], '0'), null);
});
