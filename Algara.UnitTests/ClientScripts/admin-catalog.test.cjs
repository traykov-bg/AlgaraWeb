const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');

const source = fs.readFileSync(path.join(__dirname, '../../Algara.Web/wwwroot/js/admin-catalog.js'), 'utf8');

function node(props = {}) {
    return {
        events: {}, attrs: {},
        addEventListener(name, handler) { this.events[name] = handler; },
        setAttribute(name, value) { this.attrs[name] = value; },
        getAttribute(name) { return this.attrs[name]; },
        click() { this.events.click({ target: this }); },
        focus() { this.focused = true; },
        ...props
    };
}

function run(elements, ids = {}, globals = {}) {
    const document = {
        querySelector: key => elements[key],
        querySelectorAll: key => elements[key] ?? [],
        getElementById: key => ids[key]
    };
    vm.runInNewContext(source, { document, queueMicrotask, ...globals });
}

test('fabric fallback tone shows the stored colour and updates the swatch live', () => {
    const input = node({ value: '#a48871' }), patch = node({ style: {} }), output = node();
    const tone = node({ querySelector: key => ({ input, '.ac-patch': patch, output })[key] });
    run({ '[data-tone]': tone });
    assert.equal(patch.style.backgroundColor, '#a48871');
    assert.equal(output.textContent, '#A48871');
    input.value = '#012abc';
    input.events.input();
    assert.equal(patch.style.backgroundColor, '#012abc');
    assert.equal(output.textContent, '#012ABC');
});

test('slide preview opens only the adjacent slide without submitting its movement forms', () => {
    const filters = node({ querySelector: () => node() });
    const calls = [];
    const buttons = [3, 5].map(n => node({ closest: () => ({
        previousElementSibling: { querySelector: selector => selector === 'summary' && { click: () => calls.push(n) } }
    }) }));
    run({ '[data-promo-filters]': filters, '[data-slide-preview]': buttons });
    buttons[1].click();
    assert.deepEqual(calls, [5]);
});

function product(service = false) {
    const panes = ['ac-base', 'ac-gallery', 'ac-variants', 'ac-delivery'].map(id =>
        node({ id, contains: field => field.pane === id }));
    const buttons = panes.map(pane => node({ attrs: { 'aria-controls': pane.id } }));
    const kind = node({ checked: service });
    const form = node({ querySelector: key => key === '[data-product-kind]' ? kind : null });
    const tabs = node({ querySelectorAll: () => buttons, closest: () => form });
    run({ '[data-product-tabs]': tabs }, Object.fromEntries(panes.map(pane => [pane.id, pane])));
    return { panes, buttons, form, kind };
}

test('product tabs support keyboard navigation and show the first invalid field before validation focuses it', () => {
    const { panes, buttons, form } = product();
    assert.deepEqual(panes.map(p => p.hidden), [false, true, true, true]);
    buttons[0].events.keydown({ key: 'ArrowLeft', preventDefault() {} });
    assert.equal(buttons[3].focused, true);
    assert.equal(buttons[3].attrs['aria-selected'], 'true');
    form.events.invalid({ target: { pane: 'ac-variants', closest: () => null } });
    form.events.invalid({ target: { pane: 'ac-delivery', closest: () => null } });
    assert.deepEqual(panes.map(p => p.hidden), [true, true, false, true]);
});

test('service mode restricts navigation to the basic data tab and allows a new product to switch back', () => {
    const { buttons, kind } = product(true);
    assert.deepEqual(buttons.map(b => b.hidden), [false, true, true, true]);
    kind.checked = false;
    kind.events.change();
    assert.ok(buttons.every(b => !b.hidden));
});

test('multi-category selection retains the uncategorised flag across filter changes', () => {
    const selected = ['0', '8'].map(value => node({ value, closest: () => ({ textContent: 'Категория ' + value }) }));
    const label = node();
    const filters = node({ elements: { cats: {} }, querySelector: () => label, querySelectorAll: () => selected });
    run({ '[data-product-filters]': filters });
    assert.equal(filters.elements.cats.value, '0,8');
    selected.shift();
    filters.events.change();
    assert.equal(filters.elements.cats.value, '8');
    assert.equal(label.textContent, 'Категория 8');
});

test('photo preview can be cancelled, replaced or removed without keeping a stale file', () => {
    const clear = node(), remove = node(), image = node({ dataset: { current: '/saved.jpg' }, removeAttribute(name) { delete this[name]; } });
    const input = node({
        files: [], setCustomValidity(value) { this.error = value; },
        reportValidity() { this.reported = true; }
    });
    Object.defineProperty(input, 'value', { set(value) { if (value === '') this.files = []; } });
    const editor = node({ querySelector: key => ({ '[type=checkbox]': remove, '[type=file]': input, '[data-photo-clear]': clear, img: image })[key] });
    const revoked = [];
    run({ '[data-photo-editor]': [editor] }, {}, { URL: {
        createObjectURL: () => 'blob:preview', revokeObjectURL: value => revoked.push(value)
    } });
    input.files = [{ type: 'image/webp', size: 1024 }];
    input.events.change();
    assert.equal(image.src, 'blob:preview');
    clear.click();
    assert.equal(image.src, '/saved.jpg');
    assert.deepEqual(revoked, ['blob:preview']);
    input.files = [{ type: 'image/jpeg', size: 5 * 1024 * 1024 + 1 }];
    input.events.change();
    assert.equal(input.reported, true);
    remove.checked = true;
    remove.events.change();
    assert.equal(image.hidden, true);
    assert.equal(input.files.length, 0);
    assert.equal(input.error, '');
    remove.checked = false;
    remove.events.change();
    assert.equal(image.src, '/saved.jpg');
});
