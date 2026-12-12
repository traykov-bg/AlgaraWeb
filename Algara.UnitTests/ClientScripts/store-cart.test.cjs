const test = require('node:test');
const assert = require('node:assert/strict');
const { edits, undoFor } = require('../../Algara.Web/wwwroot/js/store-cart.js');

test('Cart saves one request at a time and keeps only each variant’s latest queued quantity', async () => {
    const calls = [];
    let release;
    const first = new Promise(resolve => { release = resolve; });
    const queue = edits(async (key, value) => {
        calls.push([key, value]);
        if (calls.length === 1) await first;
        return true;
    });

    assert.equal(queue.busy(), false);
    queue.pending.set('1-11', '2');
    assert.equal(queue.busy(), true);
    const saving = queue.flush();
    queue.pending.set('1-11', '3');
    queue.pending.set('1-12', '2');
    queue.pending.set('1-11', '4');
    const checkout = queue.flush();
    assert.equal(saving, checkout);
    assert.deepEqual(calls, [['1-11', '2']]);
    assert.equal(queue.busy(), true);
    release();
    assert.equal(await checkout, true);
    assert.deepEqual(calls, [['1-11', '2'], ['1-11', '4'], ['1-12', '2']]);
    assert.equal(queue.busy(), false);
});

test('Cart refuses immediate checkout if a quantity was rejected even when the next one saved', async () => {
    const calls = [];
    const queue = edits(async key => {
        calls.push(key);
        return key !== '1-';
    });
    queue.pending.set('1-', '95');
    queue.pending.set('2-', '3');
    assert.equal(await queue.flush(), false);
    assert.deepEqual(calls, ['1-', '2-']);
    assert.equal(queue.busy(), false);
});

test('Cart stops on a failed response without replaying the POST or racing another write', async () => {
    const calls = [];
    const queue = edits(async key => {
        calls.push(key);
        throw new Error('Connection lost');
    });
    queue.pending.set('1-', '5');
    queue.pending.set('2-', '3');
    await assert.rejects(queue.flush(), /Connection lost/);
    assert.deepEqual(calls, ['1-']);
    assert.deepEqual([...queue.pending], [['2-', '3']]);
});

test('Cart undo records the exact removed variant and position, or all lines after clearing', () => {
    const rows = [
        { cartLine: '1-11', issue: 'None', quantity: '1' },
        { cartLine: '1-12', issue: 'None', quantity: '4' }
    ];
    assert.deepEqual(undoFor(rows, '1-12'), { rows: [rows[1]], position: 1 });
    assert.deepEqual(undoFor(rows), { rows, position: 0 });
    assert.equal(undoFor(rows, '2-'), null);
    assert.equal(undoFor([]), null);
});

test('Cart cannot offer to restore expired or unavailable lines', () => {
    const rows = [
        { cartLine: '1-', issue: 'None' },
        { cartLine: '2-', issue: 'InactiveProduct' }
    ];
    assert.equal(undoFor(rows), null);
    assert.equal(undoFor(rows, '2-'), null);
    assert.deepEqual(undoFor(rows, '1-'), { rows: [rows[0]], position: 0 });
});
