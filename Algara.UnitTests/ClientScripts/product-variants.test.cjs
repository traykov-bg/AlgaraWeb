const assert = require('node:assert/strict');
const test = require('node:test');
const { initializePicker } = require('../../Algara.Web/wwwroot/js/product-variants.js');

function node(attrs = {}) {
    const classes = new Set();
    const handlers = {};
    return {
        attrs, classes, handlers, hidden: false, value: '', textContent: '',
        getAttribute: name => attrs[name] ?? '',
        setAttribute: (name, value) => { attrs[name] = value; },
        removeAttribute: name => { delete attrs[name]; },
        classList: { toggle: (name, active) => active ? classes.add(name) : classes.delete(name) },
        addEventListener: (event, handler) => { (handlers[event] ??= []).push(handler); },
        fire(event, args = {}) {
            let prevented = false;
            (handlers[event] ?? []).forEach(handler => handler({ preventDefault() { prevented = true; }, ...args }));
            return prevented;
        },
        focus() { this.focused = true; }
    };
}

function fixture(options = {}) {
    const cards = [node(), node(), node()];
    const events = [];
    const choices = [
        node({ 'data-variant-id': '1', 'data-fabric': '10', 'data-name': 'Linen / Beige', 'data-price': '900.00 €', 'data-original': '1000.00 €', 'data-status': 'In stock', 'data-image': '/exact.jpg', 'data-exact-image': 'true' }),
        node({ 'data-variant-id': '2', 'data-fabric': '10', 'data-name': 'Linen / Blue', 'data-price': '900.00 €', 'data-original': '1000.00 €', 'data-inquiry': 'false', 'data-status': 'Made to order', 'data-image': '/base.jpg', 'data-exact-image': 'false' }),
        node({ 'data-variant-id': '3', 'data-fabric': '11', 'data-name': 'Velvet / Rose', 'data-price': '980.13 €', 'data-original': '1080.13 €', 'data-status': 'Availability not specified', 'data-image': '/base.jpg', 'data-exact-image': 'false' })
    ];
    Object.assign(choices[0].attrs, { 'data-color': 'Beige', 'data-swatch-image': '/beige.jpg', 'data-availability': 'InStock' });
    Object.assign(choices[1].attrs, { 'data-color': 'Blue', 'data-swatch-hex': '#14277a', 'data-availability': 'MadeToOrder' });
    Object.assign(choices[2].attrs, { 'data-color': 'Rose', 'data-inquiry': 'true', 'data-availability': 'Unknown', 'data-surcharge': '80.13 €' });
    for (let index = 3; index < (options.count || 3); index++) {
        cards.push(node());
        choices.push(node({ ...choices[0].attrs, 'data-variant-id': String(index + 1), 'data-name': 'Linen / Color ' + (index + 1) }));
    }
    choices.forEach((choice, index) => { choice.closest = () => cards[index]; });
    const fabric = options.noFabric ? null : node();
    const filters = node(); filters.hidden = true;
    const output = Object.fromEntries(['price', 'original', 'name', 'status'].map(name => ['[data-variant-' + name + ']', node()]));
    output['[data-selected-color]'] = node();
    output['[data-cart-variant]'] = node();
    output['.detail-quantity input'] = node();
    output['[data-product-action]'] = node({ 'data-cart-action': '/Order/Add', 'data-inquiry-action': '/inquiries/product', 'data-cart-label': 'Add', 'data-inquiry-label': 'Inquire' });
    output['[data-product-submit]'] = node();
    output['[data-product-action-label]'] = node();
    output['[data-product-action-icon]'] = node();
    const compare = node(), dialog = node(), close = node(), zoom = node();
    const fabricButtons = options.noFabric ? [] : ['10', '11'].map(id => node({ 'data-select-fabric': id }));
    compare.hidden = zoom.hidden = true;
    if (!options.noDialog) dialog.showModal = () => { dialog.open = true; };
    dialog.close = () => { dialog.open = false; };
    dialog.querySelector = selector => selector === '[data-fabric-close]' ? close : null;
    dialog.getBoundingClientRect = () => ({ left: 10, right: 200, top: 10, bottom: 300 });
    const grid = node();
    grid.scrollTop = 0;
    grid.clientHeight = 390;
    grid.scrollHeight = Math.ceil(choices.length / 5) * 70;
    grid.getBoundingClientRect = () => ({ top: 0, bottom: grid.clientHeight });
    choices.forEach((choice, index) => {
        choice.getBoundingClientRect = () => {
            const top = 10 + Math.floor(index / 5) * 70 - grid.scrollTop;
            return { top, bottom: top + 50 };
        };
    });
    const pickerNodes = {
        '[data-variant-grid]': grid,
        '[data-swatch-zoom]': zoom,
        '[data-fabric-dialog]': options.noFabric ? null : dialog,
        '[data-fabric-compare]': options.noFabric ? null : compare,
        '[data-variant-fabric]': fabric, '[data-variant-filters]': options.noFabric ? null : filters
    };
    const picker = node({ 'data-initial-variant': options.initial || '1' });
    picker.querySelector = selector => pickerNodes[selector] || null;
    picker.querySelectorAll = selector => selector === '[data-variant-id]' ? choices : selector === '[data-select-fabric]' ? fabricButtons : [];
    const detail = {
        querySelector: selector => output[selector],
        dispatchEvent: event => events.push(event)
    };
    const languageReturn = node();
    let latestUrl = null;
    const browser = {
        location: { href: 'http://localhost/Product/Detail?n=7&keep=yes' },
        history: { replaceState(_state, _unused, value) { latestUrl = value; } },
        HTMLDialogElement: options.noDialog ? undefined : class { showModal() {} },
        CustomEvent: class { constructor(type, args) { this.type = type; this.detail = args.detail; } }
    };
    initializePicker(picker, detail, { querySelectorAll: () => [languageReturn] }, browser);
    return { choices, cards, fabric, filters, grid, output, events, zoom, dialog, compare, close, fabricButtons, languageReturn, latestUrl: () => latestUrl };
}

test('gallery receives the initial variant and the changed variant with its own image flags', () => {
    const ui = fixture();
    assert.equal(ui.events[0].type, 'product:variant');
    assert.equal(ui.events[0].detail, ui.choices[0]);
    assert.equal(ui.events[0].detail.attrs['data-image'], '/exact.jpg');
    ui.choices[1].fire('click');
    assert.equal(ui.events[1].detail, ui.choices[1]);
    assert.equal(ui.events[1].detail.attrs['data-image'], '/base.jpg');
    assert.equal(ui.events[1].detail.attrs['data-exact-image'], 'false');
    assert.deepEqual(ui.choices.map(choice => choice.attrs['aria-pressed']), ['false', 'true', 'false']);
    assert.equal(ui.output['[data-variant-status]'].textContent, 'Made to order');
});

test('the add-to-cart identity follows the visible selected variant', () => {
    const ui = fixture();
    assert.equal(ui.output['[data-cart-variant]'].value, '1');
    ui.choices[1].fire('click');
    assert.equal(ui.output['[data-cart-variant]'].value, '2');
    ui.fabric.value = '11';
    ui.fabric.fire('change');
    assert.equal(ui.output['[data-cart-variant]'].value, '3');
});

test('selection preserves the full server price and language URL without separate surcharge or code fields', () => {
    const ui = fixture();
    ui.fabric.value = '11';
    ui.fabric.fire('change');
    assert.equal(ui.output['[data-variant-price]'].textContent, '980.13 €');
    assert.equal(ui.output['[data-variant-original]'].textContent, '1080.13 €');
    assert.equal(ui.output['[data-variant-name]'].textContent, 'Velvet / Rose');
    assert.equal(ui.latestUrl(), '/Product/Detail?n=7&keep=yes&variant=3');
    assert.equal(ui.languageReturn.value, '/Product/Detail?n=7&keep=yes&variant=3');
});

test('changing fabric shows its colors and selects an actual color in that fabric', () => {
    const ui = fixture();
    ui.fabric.value = '11';
    ui.fabric.fire('change');
    assert.deepEqual(ui.cards.map(card => card.hidden), [true, true, false]);
    assert.equal(ui.choices[2].attrs['aria-pressed'], 'true');
});

test('more than twenty colors stay selectable without search controls', () => {
    const ui = fixture({ count: 50 });
    assert.equal(ui.cards.filter(card => !card.hidden).length, 49);
    ui.choices[0].fire('keydown', { key: 'End' });
    assert.equal(ui.choices[49].focused, true);
    assert.equal(ui.output['[data-variant-name]'].textContent, 'Linen / Color 50');
    assert.equal(ui.latestUrl(), '/Product/Detail?n=7&keep=yes&variant=50');
});

test('a deep-linked colour remains visible in a long swatch grid before and after changing fabrics', () => {
    const ui = fixture({ count: 50, initial: '50' });
    assert.ok(ui.grid.scrollTop > 0);
    assert.ok(ui.choices[49].getBoundingClientRect().bottom < ui.grid.clientHeight);
    ui.fabric.value = '11';
    ui.fabric.fire('change');
    assert.equal(ui.grid.scrollTop, 0);
    assert.equal(ui.output['[data-cart-variant]'].value, '3');
});

test('color-only products show every choice and update the price without filter controls', () => {
    const ui = fixture({ noFabric: true });
    assert.deepEqual(ui.cards.map(card => card.hidden), [false, false, false]);
    ui.choices[2].fire('click');
    assert.equal(ui.output['[data-variant-price]'].textContent, '980.13 €');
    assert.equal(ui.choices[2].attrs['aria-pressed'], 'true');
});

test('keyboard navigation stays within the selected fabric and supports Home, End and Space', () => {
    const ui = fixture();
    ui.choices[0].fire('keydown', { key: 'ArrowRight' });
    assert.equal(ui.choices[1].focused, true);
    assert.equal(ui.choices[1].attrs['aria-pressed'], 'true');
    ui.choices[1].fire('keydown', { key: 'Home' });
    assert.equal(ui.choices[0].attrs['aria-pressed'], 'true');
    ui.choices[0].fire('keydown', { key: 'End' });
    assert.equal(ui.choices[1].attrs['aria-pressed'], 'true');
    assert.equal(ui.choices[0].fire('keydown', { key: ' ' }), true);
    assert.equal(ui.choices[0].attrs['aria-pressed'], 'true');
});

test('view swatch uses the current image or hex and hides if both are missing', () => {
    const ui = fixture();
    assert.equal(ui.zoom.hidden, false);
    ui.zoom.fire('click');
    assert.equal(ui.events.at(-1).type, 'product:swatch');
    assert.equal(ui.events.at(-1).detail.attrs['data-swatch-image'], '/beige.jpg');
    ui.choices[1].fire('click');
    assert.equal(ui.output['[data-selected-color]'].textContent, 'Blue');
    assert.equal(ui.zoom.hidden, false);
    ui.zoom.fire('click');
    assert.equal(ui.events.at(-1).detail.attrs['data-swatch-hex'], '#14277a');
    ui.fabric.value = '11';
    ui.fabric.fire('change');
    assert.equal(ui.zoom.hidden, true);
});

test('comparison chooses an available colour in the new fabric and updates price, status, action and return URL', () => {
    const ui = fixture();
    assert.equal(ui.compare.hidden, false);
    ui.compare.fire('click');
    assert.equal(ui.dialog.open, true);
    ui.fabricButtons[1].fire('click');
    assert.equal(ui.dialog.open, false);
    assert.equal(ui.fabric.focused, true);
    assert.equal(ui.fabric.value, '11');
    assert.deepEqual(ui.fabricButtons.map(b => b.attrs['aria-pressed']), ['false', 'true']);
    assert.equal(ui.output['[data-variant-price]'].textContent, '980.13 €');
    assert.equal(ui.output['[data-variant-status]'].attrs['data-availability'], 'Unknown');
    assert.equal(ui.output['[data-product-submit]'].attrs.formaction, '/inquiries/product');
    assert.ok(ui.output['[data-product-action-icon]'].classes.has('is-inquiry'));
    assert.equal(ui.events.at(-1).detail.attrs['data-surcharge'], '80.13 €');
    assert.equal(ui.languageReturn.value, '/Product/Detail?n=7&keep=yes&variant=3');
});

test('comparing the same fabric or closing the dialog keeps the selected non-default colour', () => {
    const ui = fixture({ initial: '2' });
    ui.compare.fire('click');
    ui.fabricButtons[0].fire('click');
    ui.compare.fire('click');
    ui.close.fire('click');
    assert.equal(ui.dialog.open, false);
    ui.compare.fire('click');
    ui.dialog.fire('click', { target: ui.dialog, clientX: 120, clientY: 100 });
    assert.equal(ui.dialog.open, true);
    ui.dialog.fire('click', { target: ui.dialog, clientX: 1, clientY: 1 });
    assert.equal(ui.dialog.open, false);
    assert.equal(ui.output['[data-cart-variant]'].value, '2');
    assert.equal(ui.events.length, 1);
});

test('without dialog support only the normal fabric selector is enhanced', () => {
    const ui = fixture({ noDialog: true });
    assert.equal(ui.zoom.hidden, true);
    assert.equal(ui.compare.hidden, true);
    assert.equal(ui.filters.hidden, false);
    ui.fabric.value = '11';
    ui.fabric.fire('change');
    assert.equal(ui.output['[data-cart-variant]'].value, '3');
});

test('deep-linked choice selects its fabric and modified clicks keep normal link behavior', () => {
    const ui = fixture({ initial: '3' });
    assert.equal(ui.fabric.value, '11');
    assert.equal(ui.choices[2].attrs['aria-pressed'], 'true');
    assert.equal(ui.choices[0].fire('click', { ctrlKey: true }), false);
    assert.equal(ui.choices[2].attrs['aria-pressed'], 'true');
});


test('standard made-to-order variants can go straight to the cart', () => {
    const ui = fixture();
    assert.equal(ui.output['[data-product-submit]'].attrs.formaction, '/Order/Add');
    ui.choices[1].fire('click');
    assert.equal(ui.output['[data-product-submit]'].attrs.formaction, '/Order/Add');
    assert.equal(ui.output['[data-product-action]'].attrs.action, '/Order/Add');
    assert.equal(ui.output['[data-product-action-label]'].textContent, 'Add');
    assert.equal(ui.output['[data-cart-variant]'].value, '2');
});

test('an enquiry keeps the selected variant and form target even for keyboard submission', () => {
    const ui = fixture();
    Object.assign(ui.choices[1].attrs, { 'data-availability': 'Inquiry', 'data-inquiry': 'true', 'data-status': 'By inquiry' });
    ui.choices[1].fire('click');
    assert.equal(ui.output['[data-product-action]'].attrs.action, '/inquiries/product');
    assert.equal(ui.output['[data-product-submit]'].attrs.formaction, '/inquiries/product');
    assert.equal(ui.output['[data-product-action-label]'].textContent, 'Inquire');
    assert.equal(ui.output['[data-cart-variant]'].value, '2');
    ui.choices[0].fire('click');
    assert.equal(ui.output['[data-product-submit]'].attrs.formaction, '/Order/Add');
    assert.equal(ui.output['[data-product-action-label]'].textContent, 'Add');
    assert.equal(ui.output['[data-product-action]'].attrs.action, '/Order/Add');
});

test('a sold-out stock-only variant hides and disables ordering until a stocked variant is selected', () => {
    const ui = fixture();
    Object.assign(ui.choices[1].attrs, { 'data-availability': 'OutOfStock', 'data-status': 'Out of stock' });
    const form = ui.output['[data-product-action]'];
    const button = ui.output['[data-product-submit]'];
    const quantity = ui.output['.detail-quantity input'];
    quantity.value = '4';
    ui.choices[1].fire('click');
    assert.equal(ui.output['[data-variant-status]'].textContent, 'Out of stock');
    assert.equal(ui.output['[data-cart-variant]'].value, '2');
    assert.equal(form.hidden, true);
    assert.equal(button.disabled, true);
    assert.equal(quantity.disabled, true);
    assert.equal(form.attrs.action, undefined);
    assert.equal(button.attrs.formaction, undefined);

    ui.choices[0].fire('click');
    assert.equal(form.hidden, false);
    assert.equal(button.disabled, false);
    assert.equal(quantity.disabled, false);
    assert.equal(quantity.value, '4');
    assert.equal(form.attrs.action, '/Order/Add');
    assert.equal(button.attrs.formaction, '/Order/Add');
    assert.equal(ui.output['[data-cart-variant]'].value, '1');
});
