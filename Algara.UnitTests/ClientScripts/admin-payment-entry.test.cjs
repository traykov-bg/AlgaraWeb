const test = require('node:test');
const assert = require('node:assert/strict');
const { readFileSync } = require('node:fs');
const { runInNewContext } = require('node:vm');
const source = readFileSync(require.resolve('../../Algara.Web/wwwroot/js/payments.js'), 'utf8');

function fixture(nested) {
    const field = value => ({ value, addEventListener(type, handler) { this[type] = handler; } });
    const kind = field('0'), method = field('12'), original = field(''), reason = field(''), methodSection = {}, reversal = {};
    original.options = [
        { value: '', dataset: {} },
        { value: '1', dataset: { canCorrect: 'true', canRefund: 'true', method: 'Каса', limit: '50,00' } },
        { value: '2', dataset: { canCorrect: 'true', canRefund: 'false', method: 'POS', limit: '23,50' } },
        { value: '3', dataset: { canCorrect: 'false', canRefund: 'true', method: 'Център', limit: '21,30' } }
    ];
    original.replaceChildren = (...options) => { original.options = options; };
    Object.defineProperty(original, 'selectedOptions', { get() { return original.options.filter(x => x.value === this.value); } });
    const limit = { dataset: { label: 'До', balance: '90,40' } };
    const note = { dataset: { note: 'Бележка', reason: 'Причина' } };
    const form = {
        closest: () => null,
        querySelector(key) {
            return { '[name="Kind"]': kind, '[name="MethodN"]': method, '[name="ReversesN"]': original,
                '[name="Note"]': reason, '[data-payment-method]': methodSection, '[data-reversal]': reversal,
                '[data-payment-limit]': limit, '[data-payment-note]': note }[key];
        }
    };
    const root = { querySelector: key => key === '[data-payment-form]' ? form : null };
    const events = [];
    runInNewContext(source, {
        document: { querySelector: nested ? () => null : root.querySelector, querySelectorAll: () => [],
            addEventListener: (key, call) => { if (key === 'admin:editor') events.push(call); } }
    });
    if (nested) events.forEach(handler => handler({ detail: { root } }));
    return { kind, method, original, reason, methodSection, reversal, limit, note };
}

for (const nested of [true, false]) {
    test('payment entry refreshes limits and eligible operations ' + (nested ? 'in the side panel' : 'on the full page'), () => {
        const { kind, method, original, reason, methodSection, reversal, limit, note } = fixture(nested);
        assert.equal(limit.textContent, 'До 90,40 €');
        assert.equal(reversal.hidden, true);
        kind.value = '1';
        kind.change();
        assert.equal(methodSection.hidden, true);
        assert.equal(method.disabled, true);
        assert.equal(reason.required, true);
        assert.equal(note.textContent, 'Причина');
        assert.deepEqual(original.options.map(o => o.value), ['', '1', '2']);
        original.value = '2';
        original.change();
        assert.equal(limit.textContent, 'До 23,50 € · POS');
        kind.value = '2';
        kind.change();
        assert.equal(original.value, '');
        assert.equal(method.disabled, false);
        assert.equal(method.value, '12');
        assert.equal(method.required, true);
        assert.deepEqual(original.options.map(o => o.value), ['', '1', '3']);
        original.value = '1';
        original.change();
        assert.equal(limit.textContent, 'До 50,00 €');
    });
}
