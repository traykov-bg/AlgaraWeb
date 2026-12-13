const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
const test = require('node:test');

const source = fs.readFileSync(path.join(__dirname, '../../Algara.Web/wwwroot/js/store-delivery.js'), 'utf8');

function fixture(search = '', missingPanel) {
    const methods = ['van', 'courier', 'pickup'];
    const panels = methods.filter(id => id !== missingPanel).map(id => ({ id, hidden: false }));
    const buttons = methods.map(id => ({
        'aria-controls': id,
        getAttribute(name) { return this[name]; },
        setAttribute(name, value) { this[name] = value; },
        addEventListener(type, fn) { this[type] = fn; }
    }));
    const modes = { hidden: true, querySelectorAll: selector => selector === 'button[aria-controls]' ? buttons : [] };
    const fields = ['header', 'footer'].map(() => ({ value: '/shop/Home/Delivery' + search }));
    const document = {
        querySelector: selector => selector === '.ixShip .ixModes' ? modes : null,
        querySelectorAll: selector => selector === '.algara-language-selector input[name="returnUrl"]' ? fields : [],
        getElementById: id => panels.find(panel => panel.id === id) || null
    };
    vm.runInNewContext(source, { document, URL, URLSearchParams, location: { origin: 'https://store.test', search } });

    function check(selected) {
        assert.equal(modes.hidden, false);
        assert.deepEqual(panels.filter(panel => !panel.hidden).map(panel => panel.id), [selected]);
        assert.deepEqual(buttons.map(button => button['aria-pressed']), methods.map(id => String(id === selected)));
    }
    return { modes, buttons, panels, fields, check };
}

test('delivery defaults to Algara transport for missing and unrecognised methods', () => {
    fixture().check('van');
    const { check, fields } = fixture('?method=unknown&ref=home');
    check('van');
    for (const field of fields) assert.equal(field.value, '/shop/Home/Delivery?ref=home');
});

test('a language return restores the selected delivery method', () => {
    for (const method of ['courier', 'pickup']) fixture('?method=' + method).check(method);
});

test('selecting a delivery method updates both language forms without losing the path base or other parameters', () => {
    const { check, fields, buttons } = fixture('?ref=cart');
    const [van, courier, pickup] = buttons;
    for (const [button, method] of [[courier, 'courier'], [pickup, 'pickup'], [van, 'van']]) {
        button.click();
        check(method);
        const suffix = method === 'van' ? '' : '&method=' + method;
        for (const field of fields) assert.equal(field.value, '/shop/Home/Delivery?ref=cart' + suffix);
    }
});

test('incomplete markup leaves all available delivery information visible and the switcher hidden', () => {
    const { modes, buttons, panels } = fixture('?method=pickup', 'courier');
    assert.equal(modes.hidden, true);
    assert.ok(panels.every(panel => !panel.hidden));
    assert.ok(buttons.every(button => !button.click));
    assert.doesNotThrow(() => vm.runInNewContext(source, { document: { querySelector: () => null } }));
});
