const test = require('node:test');
const assert = require('node:assert/strict');
const { readFileSync } = require('node:fs');
const { runInNewContext } = require('node:vm');

test('switches announce the review only when enabling accounting and preserve explicit save', () => {
    const stock = { type: 'checkbox', checked: true }, accounting = { type: 'checkbox', checked: false };
    const save = { dataset: { docModes: '0 1' } }, review = { dataset: { docModes: '2' } };
    const listeners = {}, window = { addEventListener(name, callback) { this[name] = callback; } };
    const form = {
        hasAttribute: key => key === 'data-order-documents',
        querySelector: key => key === '#StockDocumentsEnabled' ? stock : accounting,
        querySelectorAll: key => key === '[data-doc-modes]' ? [save, review] : [stock, accounting],
        addEventListener(name, callback, capture) { if (!capture) listeners[name] = callback; }
    };
    runInNewContext(readFileSync(require.resolve('../../Algara.Web/wwwroot/js/admin-settings.js'), 'utf8'),
        { window, document: { querySelectorAll: () => [form] } });

    assert.equal(save.hidden, false);
    assert.equal(review.hidden, true);
    accounting.checked = true;
    listeners.change();
    assert.equal(save.hidden, true);
    assert.equal(review.hidden, false);
    assert.equal(window.algaraSettings.dirty(form), true);
    stock.checked = false;
    listeners.change();
    assert.equal(review.hidden, true);
    assert.equal(accounting.checked, false);
    assert.equal(accounting.disabled, true);
    stock.checked = true;
    listeners.change();
    assert.equal(accounting.disabled, false);
    assert.equal(review.hidden, true);
    accounting.checked = true;
    listeners.change();
    listeners.submit({ defaultPrevented: false });
    window.beforeunload({ preventDefault: () => assert.fail('Unexpected warning on explicit save') });
});
