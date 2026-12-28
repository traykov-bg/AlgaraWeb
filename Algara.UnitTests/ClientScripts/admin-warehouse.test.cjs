const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
const script = path.join(__dirname, '../../Algara.Web/wwwroot/js/admin-warehouse.js');
const { scaled, convert, money, deliveryAmounts, transferAmounts } = require(script);
const line = (price, qty, gross = false, discount = 0) => ({
    micros: scaled(price), qty, gross, discount: scaled(discount, 2)
});

test('warehouse accepts comma and dot and keeps six decimal places', () => {
    assert.equal(scaled('12,123456'), 12123456n);
    assert.equal(scaled('12.10'), 12100000n);
    for (const invalid of ['1e4', '0.1234567', '1 234', '3.,5', '', '1,', '0x10', '-12', '1234567890123'])
        assert.equal(scaled(invalid), null);
    assert.equal(scaled('5,345', 2), null);
});

test('delivery generates the same debt when entered gross or net', () => {
    const expected = { net: 30000n, vat: 6000n, gross: 36000n, byLine: [36000n] };
    assert.deepEqual(deliveryAmounts([line('75', 4)]), expected);
    assert.deepEqual(deliveryAmounts([line('90', 4, true)]), expected);
    assert.equal(convert('75', false, true), '90,00');
    assert.equal(convert('90', true, false), '75,00');
    assert.equal(deliveryAmounts([line('75',4), line('400',1)]).gross, 84000n);
});

test('line discount and original gross unit price survive two VAT display conversions', () => {
    assert.equal(convert('10,00', true, false), '8,33');
    assert.equal(convert('10,00', true, true), '10,00');
    assert.deepEqual(deliveryAmounts([line('10', 3, true)]),
        { net: 2500n, vat: 500n, gross: 3000n, byLine: [3000n] });
    assert.deepEqual(deliveryAmounts([line('10', 3, true, '10.00'), line('5.20', 1, false, 100)]),
        { net: 2250n, vat: 450n, gross: 2700n, byLine: [2700n, 0n] });
});

test('gross distribution conserves the total to a cent with stable row order', () => {
    const amounts = deliveryAmounts([line('0.02',1), line('0.02',1), line('0.02',1)]);
    assert.deepEqual(amounts.byLine, [3n,2n,2n]);
    assert.equal(amounts.net + amounts.vat, amounts.gross);
    const large = deliveryAmounts(Array.from({ length: 100 }, () => line(999999.99,9999,false,'33,33')));
    assert.equal(large.byLine.reduce((sum,n) => sum + n, 0n), large.gross);
});

test('transfer weights reserved units and values only the actual moved quantity', () => {
    const from = { quantity: 3, value: scaled('1380') };
    const to = { quantity: 2, value: scaled('800') };
    assert.deepEqual(transferAmounts(from,to,1,null),
        { value: scaled('460'), difference: 0n, target: scaled('420') });
    assert.deepEqual(transferAmounts(from,to,1,scaled('475')),
        { value: scaled('475'), difference: scaled('15'), target: scaled('425') });
    assert.deepEqual(transferAmounts(from,to,2,scaled('400')),
        { value: scaled('800'), difference: -scaled('120'), target: scaled('400') });
    assert.equal(money(-5n), '−0,05 €');
});

function field(props = {}) {
    return Object.assign({
        value: '', dataset: {}, hidden: false, children: [],
        addEventListener(type, cb) { this[type] = cb; },
        replaceChildren(...children) { this.children = children; },
        append(...children) { this.children.push(...children); },
        dispatchEvent(event) { this[event.type]?.(event); },
        after(element) { this.afterElement = element; },
        setCustomValidity(value) { this.validityMessage = value; },
        querySelector(selector) { return this.inputs[selector]; },
        contains() { return false; },
        focus() {}
    }, props);
}
function picker(fetch) {
    const input = field(), list = field(), id = field(), status = field();
    const box = field({ dataset: { url: '/suppliers' }, inputs: {
        'input[type="search"]': input, '.wh-options': list, '[name=PartnerN]': id, '[role=status]': status
    }});
    let callback;
    vm.runInNewContext(fs.readFileSync(script, 'utf8'), {
        document: { createElement: () => field(), querySelector: key => key === '[data-wh-supplier]' ? box : null },
        fetch, AbortController, setTimeout: fn => { callback = fn; }, clearTimeout: () => { callback = null; }
    });
    return { id, list, status, input, type(value) { input.value = value; input.input(); return callback?.(); } };
}

test('supplier picker ignores superseded responses and requires a fresh selection after editing', async () => {
    const response = n => ({ ok: true, json: async () => [{ n, name: '<Фирма>', code: '00009' }] });
    let resolve;
    const previous = new Promise(done => { resolve = done; });
    const ui = picker(q => q.endsWith('first') ? previous : response(22));
    const pending = ui.type('first');
    await ui.type('second');
    resolve(response(11));
    await pending;
    assert.equal(ui.list.children[0].textContent, '<Фирма> · 00009');
    ui.list.children[0].click();
    assert.equal(ui.id.value, 22);
    assert.equal(ui.input.validityMessage, '');
    ui.type('x');
    assert.equal(ui.id.value, '');
    assert.ok(ui.input.validityMessage);
    ui.type('');
    assert.equal(ui.input.validityMessage, '');
});

function operationFixture(operation, initial = [], options = {}) {
    const form = field({ dataset: { operation, cost: options.noCost ? 'false' : 'true' }, inputs: {} });
    const nodes = form.inputs;
    for (const key of ['#wh-store', '#wh-find', '#wh-note', '[type=submit]', '[data-wh-preview]', '[data-wh-empty]',
        '#wh-date', '#wh-due', '[data-net]', '[data-vat]', '[data-gross]']) nodes[key] = field();
    nodes['#wh-store'].value = '12';
    const product = { productN: 415, variantN: 2, sku: '415-B', name: 'Стол', variant: 'Бежов', stores: [
        { storeN: 12, quantity: 3, reserved: 1, value: 1380, version: 'v1' },
        { storeN: 7, quantity: 2, reserved: 0, value: 800, version: 'v2' }
    ] };
    if (options.noCost) for (const balance of product.stores) delete balance.value;
    nodes['[data-wh-initial]'] = field({ textContent: JSON.stringify({ lines: initial, products: [product] }) });
    if (operation === 'delivery') nodes['#wh-basis'] = field({ value: 'false' });
    if (operation === 'transfer')
        nodes['#wh-destination'] = field({ value: '', options: [field({ value: '12' }), field({ value: '7' })] });
    const rows = [];
    nodes['[data-wh-lines]'] = { append(row) { rows.push(row); } };
    function cloneNode() {
        const row = field({ inputs: {}, remove() { rows.splice(rows.indexOf(row), 1); } });
        for (const key of ['name','sku','available','price-label','total','price','replace','remove'])
            row.inputs['[data-' + key + ']'] = field();
        const keys = ['ProductN', 'VariantN', 'Quantity', 'Version', 'UnitPrice', 'UnitPriceIncludesVat'];
        if (options.fixedPrice) {
            delete row.inputs['[data-price]'];
            keys.splice(4);
        }
        if (operation === 'delivery') keys.push('Discount');
        row.keys = Object.fromEntries(keys.map(key => [key,field({ dataset: { key }, focus(){}, select(){} })]));
        for (const key of keys) row.inputs['[data-key="' + key + '"]'] = row.keys[key];
        row.querySelectorAll = () => Object.values(row.keys);
        return row;
    }
    nodes['[data-wh-template]'] = { content: { firstElementChild: { cloneNode } } };
    const list = field();
    nodes['[data-wh-products]'] = field({ dataset: { url: '/products' }, inputs: {
        'input[type="search"]': nodes['#wh-find'], '.wh-options': list, '[role=status]': field()
    } });
    let callback;
    vm.runInNewContext(fs.readFileSync(script, 'utf8'), {
        document: { createElement: () => field(), querySelector: key => key === '[data-wh-post]' ? form : null },
        fetch: options.lookup ?? (() => ({ ok: true, json: async () => [product] })),
        AbortController, setTimeout: fn => { callback = fn; }, clearTimeout() { callback = null; }
    });
    return {
        nodes, rows, form, list,
        type(value) {
            nodes['#wh-find'].value = value;
            nodes['#wh-find'].input();
            return callback?.();
        },
        async add() {
            nodes['#wh-find'].value = '415';
            nodes['#wh-find'].input();
            await callback();
            list.children[0].click();
        }
    };
}

test('adding and removing articles renumbers hidden fields and preserves original basis and price', async () => {
    const { rows, nodes, add } = operationFixture('delivery');
    assert.equal(nodes['[type=submit]'].disabled, true);
    await add();
    await add();
    assert.equal(rows[1].keys.ProductN.name, 'Lines[1].ProductN');
    rows[0].inputs['[data-remove]'].click();
    assert.equal(rows.length, 1);
    const row = rows[0];
    assert.equal(row.keys.ProductN.name, 'Lines[0].ProductN');
    assert.equal(row.keys.VariantN.value, 2);
    assert.equal(row.keys.Version.value, 'v1');
    const basis = nodes['#wh-basis'];
    basis.value = 'true';
    basis.change();
    row.keys.Quantity.value = 3;
    row.inputs['[data-price]'].value = '10,00';
    row.inputs['[data-price]'].input();
    assert.equal(nodes['[data-net]'].textContent, '25,00 €');
    assert.equal(nodes['[data-gross]'].textContent, '30,00 €');
    basis.value = 'false';
    basis.change();
    assert.equal(row.inputs['[data-price]'].value, '8,33');
    assert.equal(row.keys.UnitPrice.value, '10,00');
    assert.equal(row.keys.UnitPriceIncludesVat.value, 'true');
    assert.equal(nodes['[data-net]'].textContent, '25,00 €');
    row.inputs['[data-price]'].value = '8,35';
    row.inputs['[data-price]'].input();
    assert.equal(row.keys.UnitPriceIncludesVat.value, 'false');
    assert.equal(nodes['[data-net]'].textContent, '25,05 €');
    row.inputs['[data-remove]'].click();
    assert.equal(nodes['[type=submit]'].disabled, true);
});

test('moving an item shows destination weighted price and requires reason only on a revaluation', () => {
    const { rows, nodes } = operationFixture('transfer', [{ productN: 415, variantN: 2, quantity: 1 }]);
    assert.equal(nodes['#wh-destination'].value, '7');
    assert.match(nodes['[data-wh-preview]'].textContent, /420,00/);
    const price = rows[0].inputs['[data-price]'];
    price.value = '475';
    price.input();
    assert.equal(nodes['#wh-note'].required, true);
    assert.match(nodes['[data-wh-preview]'].textContent, /425,00.*15,00/);
    price.value = '460';
    price.input();
    assert.ok(!nodes['#wh-note'].required);
});

test('quantity-only transfer keeps versions and shows no cost or price field', () => {
    const { rows, nodes } = operationFixture('transfer', [{ productN: 415, variantN: 2, quantity: 1 }],
        { fixedPrice: true, noCost: true });
    assert.equal(rows[0].keys.Version.value, 'v1');
    assert.equal(rows[0].keys.UnitPrice, undefined);
    assert.doesNotMatch(rows[0].inputs['[data-available]'].textContent, /Средно|€/);
    assert.equal(rows[0].inputs['[data-total]'].textContent, '1 бр.');
    assert.match(nodes['[data-wh-preview]'].textContent, /3 бр\./);
    assert.doesNotMatch(nodes['[data-wh-preview]'].textContent, /€/);
});

test('read-only cost shows a transfer preview without a revaluation field', () => {
    const { rows, nodes } = operationFixture('transfer', [{ productN: 415, variantN: 2, quantity: 1 }],
        { fixedPrice: true });
    assert.equal(rows[0].keys.UnitPrice, undefined);
    assert.match(nodes['[data-wh-preview]'].textContent, /420,00/);
    assert.ok(!nodes['#wh-note'].required);
});

function productLookup() {
    const calls = [];
    const screen = operationFixture('delivery', [], {
        lookup: (url, init) => new Promise((resolve, reject) => {
            calls.push({ init, reject, finish: n => resolve({ ok: true, json: async () => [
                { productN: n, variantN: null, sku: 'sku-' + n, name: 'Стол ' + n, stores: [] }
            ] }) });
        })
    });
    const box = screen.nodes['[data-wh-products]'];
    const status = box.querySelector('[role=status]');
    return { ...screen, box, status, calls };
}

test('rapid product search finishes SQL requests but only the latest occurrence of a query can change the list', async () => {
    const { type, calls, list, status, rows } = productLookup();
    const first = type('ст');
    const second = type('сто');
    const last = type('ст');
    assert.equal(calls.length, 3);
    for (const { init } of calls) assert.notEqual(init.signal?.aborted, true);
    calls[2].finish(42);
    await last;
    calls[0].finish(1);
    calls[1].reject(new Error('late error'));
    await Promise.all([first, second]);
    assert.equal(list.children.length, 1);
    assert.match(list.children[0].textContent, /sku-42/);
    assert.equal(status.textContent, 'Намерени · 1');
    list.children[0].click();
    assert.equal(rows[0].inputs['[data-name]'].textContent, 'Стол 42');
    assert.equal(list.hidden, true);
});

test('product lookup invalidates results before the next debounce and still reports the current failure', async () => {
    const { type, calls, list, status, nodes } = productLookup();
    const first = type('м');
    nodes['#wh-find'].value = 'ма';
    nodes['#wh-find'].input();
    calls[0].reject(new Error('old'));
    await first;
    assert.equal(status.textContent, '');
    assert.equal(list.hidden, true);
    const latest = type('маса');
    calls[1].reject(new Error('current'));
    await latest;
    assert.match(status.textContent, /Грешка при търсене/);
});

test('clear, Escape and focusout dismiss pending product results without cancelling requests', async () => {
    const { type, calls, list, box, status, nodes } = productLookup();
    for (const dismiss of [
        () => type(''),
        () => box.keydown({ key: 'Escape', target: nodes['#wh-find'], preventDefault() {} }),
        () => box.focusout({ relatedTarget: null })
    ]) {
        const pending = type('шкаф');
        const call = calls.at(-1);
        dismiss();
        call.finish(12);
        await pending;
        assert.equal(list.hidden, true);
        assert.equal(status.textContent, '');
        assert.notEqual(call.init.signal?.aborted, true);
    }
});
