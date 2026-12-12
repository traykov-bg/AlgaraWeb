const test = require('node:test');
const assert = require('node:assert/strict');
const { prices, filterUrl } = require('../../Algara.Web/wwwroot/js/store-catalog.js');

const action = 'https://example.test/algara/kategorii/soft';
const input = {
    q: 'стол & маса+1', sub: 'armchair', sort: 'price_desc', pageSize: '40', page: '2',
    minPrice: '79,75', maxPrice: '350.05', inStock: 'true', onSale: 'true', view: 'list'
};
const range = prices(input.minPrice, input.maxPrice, 900);

test('Price fields support both decimal separators, inclusive endpoints and omitted bounds', () => {
    assert.deepEqual(range, { min: 79.75, max: 350.05 });
    assert.deepEqual(prices('  ', '', 900), { min: 0, max: 900 });
    assert.deepEqual(prices('12,50', '12.5', 50), { min: 12.5, max: 12.5 });
    assert.deepEqual(prices('0', '0', 1), { min: 0, max: 0 });
});

test('Do not silently change the meaning of malformed prices or a reversed range', () => {
    for (const bad of ['-2', '1e2', '1.2.3', '2 000', 'foo', '5,300', '1,234.99']) {
        assert.equal(prices(bad, '800', 900), null);
    }
    assert.equal(prices('500', '200', 900), null);
    assert.equal(prices('20', '950', 900), null);
});

test('Filtering resets the page and preserves the current search, subcategory, view and options', () => {
    const url = filterUrl(action, Object.entries(input), range);
    assert.equal(url.pathname, '/algara/kategorii/soft');
    const { page, ...expected } = input;
    assert.deepEqual(Object.fromEntries(url.searchParams), { ...expected, minPrice: '79.75' });
});

test('Category navigation clears stale subcategory but respects current edits over old link values', () => {
    const category = 'https://example.test/algara/kategorii/chairs';
    const url = filterUrl(action, Object.entries(input), range, category + '?minPrice=140&page=2');
    assert.equal(url.pathname, '/algara/kategorii/chairs');
    assert.equal(url.searchParams.has('sub'), false);
    assert.equal(url.searchParams.get('minPrice'), '79.75');
    assert.equal(url.searchParams.get('q'), input.q);
    const sub = filterUrl(action, Object.entries(input), range, category + '?sub=oak');
    assert.equal(sub.searchParams.get('sub'), 'oak');
    assert.equal(sub.searchParams.get('inStock'), 'true');
});

test('Neutral controls and empty price fields do not become active filters', () => {
    const defaults = { minPrice: '', maxPrice: ' ', sort: 'newest', pageSize: '20' };
    const url = filterUrl(action, Object.entries(defaults), prices('', '', 900));
    assert.equal(url.href, action);
});
