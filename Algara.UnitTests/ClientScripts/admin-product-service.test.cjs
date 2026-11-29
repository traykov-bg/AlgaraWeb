const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
const test = require('node:test');

const source = fs.readFileSync(path.join(__dirname, '../../Algara.Web/wwwroot/js/admin-product-service.js'), 'utf8');

function setup(service = false) {
    const sections = ['FIELDSET', 'FIELDSET', 'DIV'].map(tagName => ({
        tagName, hidden: false, disabled: false,
        classList: { toggle(name, on) { this[name] = on; } },
        draft: { quantity: '12', parcelWeight: '2.5', note: 'preserved' }
    }));
    const price = { value: '0', min: '0' };
    const kind = { checked: service, addEventListener(event, handler) { this[event] = handler; } };
    kind.form = {
        querySelectorAll: () => sections,
        querySelector: selector => selector === '[data-product-price]' ? price : null
    };
    vm.runInNewContext(source, { document: { querySelector: () => kind } });
    return { sections, price, toggle(service) { kind.checked = service; kind.change(); } };
}

test('a service loaded from the server hides physical fields and allows a zero price', () => {
    const ui = setup(true);
    assert.ok(ui.sections.every(s => s.hidden));
    assert.ok(ui.sections.filter(s => s.tagName === 'FIELDSET').every(s => s.disabled));
    assert.equal(ui.price.min, '0');
    assert.equal(ui.price.value, '0');
});

test('switching type preserves the draft while disabling physical fields for service submission', () => {
    const ui = setup();
    assert.equal(ui.price.min, '0.01');
    ui.toggle(true);
    assert.ok(ui.sections.filter(s => s.tagName === 'FIELDSET').every(s => s.disabled));
    ui.toggle(false);
    assert.ok(ui.sections.every(s => !s.hidden));
    assert.ok(ui.sections.filter(s => s.tagName === 'FIELDSET').every(s => !s.disabled));
    assert.deepEqual(ui.sections[0].draft, { quantity: '12', parcelWeight: '2.5', note: 'preserved' });
    assert.equal(ui.price.min, '0.01');
});

test('pages without a product form are left alone', () => {
    assert.doesNotThrow(() => vm.runInNewContext(source, { document: { querySelector: () => null } }));
});
