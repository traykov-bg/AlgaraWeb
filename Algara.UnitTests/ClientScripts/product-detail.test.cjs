const assert = require('node:assert/strict');
const test = require('node:test');
const { quantityControls, information } = require('../../Algara.Web/wwwroot/js/product-detail.js');

function element(props = {}) {
    const handlers = {};
    return {
        ...props,
        addEventListener(name, fn) { handlers[name] = fn; },
        fire(name, key) { handlers[name]({ key, preventDefault() {} }); },
        getAttribute(name) { return this[name]; },
        setAttribute(name, value) { this[name] = value; },
        focus() { this.focused = true; }
    };
}

test('quantity buttons follow both direct edits and native input limits', () => {
    const field = element({
        valueAsNumber: 1, min: '1', max: '99',
        stepDown() { this.valueAsNumber--; },
        stepUp() { this.valueAsNumber++; }
    });
    const steps = [-1, 1].map(step => element({ dataset: { step: String(step) }, hidden: true }));
    quantityControls({ querySelector: () => field, querySelectorAll: () => steps, classList: { add() {} } });
    assert.ok(steps[0].disabled);
    steps[1].fire('click');
    assert.equal(field.valueAsNumber, 2);
    assert.ok(!steps[0].disabled);
    field.valueAsNumber = 99;
    field.fire('input');
    assert.ok(steps[1].disabled);
    steps[0].fire('click');
    assert.equal(field.valueAsNumber, 98);
    assert.ok(!steps[1].disabled);
});

function tabsFor(keys, hash = '') {
    const tabs = keys.map(key => element({ id: 'tab-' + key, 'aria-controls': 'detail-' + key }));
    const panels = keys.map(key => element({ id: 'detail-' + key }));
    const list = element({ querySelectorAll: () => tabs, scrollIntoView() { this.scrolled = true; } });
    const link = element();
    const nodes = { '.detail-tabs': list, '[data-delivery-link]': link };
    panels.forEach(panel => { nodes['#' + panel.id] = panel; });
    information({ querySelector: key => nodes[key] }, hash);
    return { tabs, panels, link, list };
}

test('arrow navigation wraps around missing sections and the lead-time link focuses delivery', () => {
    const { tabs, panels, link, list } = tabsFor(['description', 'materials', 'delivery']);
    assert.equal(list.role, 'tablist');
    assert.deepEqual(panels.map(p => p.hidden), [false, true, true]);
    tabs[0].fire('keydown', 'ArrowLeft');
    assert.equal(tabs[2]['aria-selected'], 'true');
    tabs[2].fire('keydown', 'Home');
    assert.equal(tabs[0].tabIndex, 0);
    tabs[1].fire('click');
    assert.equal(panels[1].hidden, false);
    link.fire('click');
    assert.ok(list.scrolled && tabs[2].focused);
    assert.deepEqual(panels.map(p => p.hidden), [true, true, false]);
});

test('direct link to delivery and products with only one information panel', () => {
    const { panels } = tabsFor(['materials', 'delivery'], '#detail-delivery');
    assert.deepEqual(panels.map(p => p.hidden), [true, false]);
    const one = tabsFor(['delivery']);
    one.tabs[0].fire('keydown', 'ArrowRight');
    assert.ok(!one.panels[0].hidden);
});
