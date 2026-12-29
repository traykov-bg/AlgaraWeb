const test = require('node:test');
const assert = require('node:assert/strict');
const { mount } = require('../../Algara.Web/wwwroot/js/store-timing.js');

function fixture(checkout) {
    const listeners = {};
    const mode = { value: '0' };
    const pickup = { mode: '0', total: '31', splitLabel: 'Separate', firstDuration: '1', canRequestSplit: true };
    const van = { mode: '1', total: '35', splitLabel: 'Separate', firstDuration: '5', canRequestSplit: true };
    const request = checkout ? { checked: false, disabled: true } : null;
    const requestPanel = checkout ? { hidden: true } : null;
    const picker = { matches: () => true, parentElement: {} };
    const toggle = {}, common = {}, parcels = {};
    const buttons = ['no', 'yes'].map(value => ({
        dataset: { timingSplit: value },
        closest() { return this; },
        setAttribute(name, state) { this[name] = state; }
    }));
    const text = ['total', 'firstDuration', 'splitLabel'].map(name => ({ dataset: { timingText: name } }));
    const root = {
        dataset: { storeTiming: JSON.stringify([van, pickup]) },
        querySelector(selector) {
            return { '#RequestSplit': request, '[data-timing-request]': requestPanel,
                '[data-timing-mode]': checkout ? null : picker, '[data-timing-switch]': toggle,
                '[data-timing-common]': common, '[data-timing-parcels]': parcels }[selector];
        },
        querySelectorAll: selector => selector === '[data-timing-split]' ? buttons : text
    };
    const page = {
        addEventListener(name, fn) { listeners[name] = fn; },
        querySelector: selector => selector === '[data-store-timing]' ? root : mode
    };
    mount(page, checkout);
    return { root, listeners, mode, text, buttons, picker, toggle, common, parcels, pickup, van, request, requestPanel };
}

test('cart refresh keeps the preview choice and removes split when all items become available', () => {
    const f = fixture(false);
    assert.equal(f.text[0].textContent, '35');
    f.picker.value = '0';
    f.listeners.change({ target: f.picker });
    assert.equal(f.text[0].textContent, '31');
    f.listeners.click({ target: f.buttons[1] });
    assert.equal(f.parcels.hidden, false);
    f.root.dataset.storeTiming = JSON.stringify([{ mode: '1', total: '5' }, { mode: '0', total: '1' }]);
    f.listeners['cart:refreshed']();
    assert.equal(f.picker.value, '0');
    assert.equal(f.toggle.hidden, true);
    assert.equal(f.parcels.hidden, true);
    assert.equal(f.common.hidden, false);
    assert.equal(f.text[0].textContent, '1');
    assert.equal(f.text[1].textContent, '');
});

test('checkout uses current method before quote and the server result on every accepted quote', () => {
    const f = fixture(true);
    assert.equal(f.text[0].textContent, '31');
    f.mode.value = '1';
    f.listeners.change({ target: { matches: () => false, id: 'delivery-method' } });
    assert.equal(f.text[0].textContent, '35');
    f.listeners.click({ target: f.buttons[1] });
    assert.equal(f.buttons[1]['aria-pressed'], 'true');
    f.listeners['checkout:timing']({ detail: { ...f.van, total: '40', firstDuration: '2' } });
    assert.equal(f.text[1].textContent, '2');
    assert.equal(f.mode.value, '1');
    f.listeners.click({ target: f.buttons[0] });
    assert.equal(f.text[0].textContent, '40');
    assert.equal(f.buttons[1]['aria-pressed'], 'false');
});

test('only an explicit checkout opt-in survives comparison, method changes and eligible recalculations', () => {
    const f = fixture(true);
    assert.equal(f.requestPanel.hidden, false);
    assert.equal(f.request.disabled, false);
    assert.equal(f.request.checked, false);
    f.listeners.click({ target: f.buttons[1] });
    assert.equal(f.request.checked, false);
    f.request.checked = true;
    f.listeners.click({ target: f.buttons[0] });
    f.mode.value = '1';
    f.listeners.change({ target: { matches: () => false, id: 'delivery-method' } });
    f.listeners['checkout:timing']({ detail: { ...f.van, total: '39' } });
    assert.equal(f.request.checked, true);
    assert.equal(f.requestPanel.hidden, false);
    f.listeners['checkout:timing']({ detail: { mode: '1', total: '5', canRequestSplit: false } });
    assert.equal(f.request.checked, false);
    assert.equal(f.request.disabled, true);
    assert.equal(f.requestPanel.hidden, true);
    assert.equal(f.toggle.hidden, true);
    f.mode.value = '0';
    f.listeners.change({ target: { matches: () => false, id: 'delivery-method' } });
    assert.equal(f.request.disabled, true);
    f.listeners['checkout:timing']({ detail: f.pickup });
    assert.equal(f.request.checked, false);
    assert.equal(f.request.disabled, false);
    assert.equal(f.requestPanel.hidden, false);
});
