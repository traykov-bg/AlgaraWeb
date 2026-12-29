const test = require('node:test');
const assert = require('node:assert/strict');
const { syncAvailability } = require('../../Algara.Web/wwwroot/js/store-cart.js');

test('Cart hides stale quantities during edits and skips superseded responses', () => {
    const row = {
        dataset: { quantity: '5' },
        classList: new Set(),
        querySelector: selector => selector === '[data-cart-manufacture]' ? { id: 'notice' } : null
    };
    row.classList.toggle = (name, enabled) => enabled ? row.classList.add(name) : row.classList.delete(name);
    const input = {
        validity: { valid: true },
        setAttribute(name, value) { this[name] = value; },
        removeAttribute(name) { delete this[name]; }
    };
    function check(quantity, visible) {
        input.validity.valid = Number.isInteger(quantity);
        input.valueAsNumber = quantity;
        syncAvailability(row, input);
        assert.equal(row.classList.has('is-editing'), !visible);
        assert.equal(input['aria-describedby'], visible ? 'notice' : undefined);
    }
    check(5, true);
    check(NaN, false);
    check(6, false);
    check(7, false);
    row.dataset.quantity = '6';
    check(7, false);
    row.dataset.quantity = '7';
    check(7, true);
});

test('Cart never invents stock details for lines without a server notice', () => {
    const row = {
        dataset: { quantity: '2' },
        querySelector: () => null,
        classList: { toggle(name, enabled) { assert.equal(name, 'is-editing'); assert.equal(enabled, false); } }
    };
    syncAvailability(row, { validity: { valid: true }, valueAsNumber: 2 });
});
