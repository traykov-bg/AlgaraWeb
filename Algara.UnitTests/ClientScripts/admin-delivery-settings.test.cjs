const test = require('node:test');
const assert = require('node:assert/strict');
const { readFileSync } = require('node:fs');
const { runInNewContext } = require('node:vm');

const source = readFileSync(require.resolve('../../Algara.Web/wwwroot/js/admin-delivery-settings.js'), 'utf8');
const one = { code: '54321', type: 'с.', name: 'Село', municipality: 'Първа', region: 'Област' };
const two = { ...one, code: '01234', municipality: 'Втора' };
const three = { ...two, code: '03456', name: 'Друго' };

function setup() {
    let timer, focused;
    class Element {
        constructor(tag) { this.tag = tag; this.children = []; this.dataset = {}; this.value = ''; }
        addEventListener(name, fn) { this[name] = fn; }
        setAttribute(name, value) { this[name] = value; }
        focus() { focused = this; }
        append(...nodes) { for (const node of nodes) node.parent = this; this.children.push(...nodes); }
        prepend(...nodes) { for (const node of nodes) node.parent = this; this.children.unshift(...nodes); }
        insertCell() { const cell = new Element('td'); this.append(cell); return cell; }
        closest(tag) { return this.tag === tag ? this : this.parent.closest(tag); }
        get firstElementChild() { return this.children[0]; }
        get lastElementChild() { return this.children.at(-1); }
        replaceChildren(...nodes) { this.children = []; this.append(...nodes); this.value = ''; }
        remove() { this.parent.children.splice(this.parent.children.indexOf(this), 1); }
        select(value) { this.value = value; this.change(); }
        check(checked) { this.checked = checked; this.change(); }
    }
    const nodes = {}, calls = [];
    const root = { querySelector: key => nodes[key] ??= new Element(key) };
    const byId = id => root.querySelector('#free-' + id);
    const query = byId('query'), toggle = byId('add'), picker = byId('picker');
    const field = root.querySelector('[data-settings-field]');
    field.form = new Element('form');
    picker.hidden = true;
    query.dataset.url = '/admin/settings/delivery/settlements';
    runInNewContext(source, {
        document: { getElementById: () => root, createElement: tag => new Element(tag) },
        AbortController, URLSearchParams, Option: class { constructor(text, value) { this.text = text; this.value = value; } },
        setTimeout(fn) { timer = fn; }, clearTimeout() { timer = null; },
        fetch(url, { signal }) {
            return new Promise(resolve => calls.push({
                url, signal, reply(places, municipalities = [], ok = true) {
                    resolve({ ok, json: async () => ({ places, municipalities }) });
                    return new Promise(done => setImmediate(done));
                }
            }));
        }
    });
    function search(term) {
        if (picker.hidden) toggle.click();
        query.value = term;
        query.input();
        timer?.();
    }
    return {
        search, calls, toggle, picker, query, byId, focused: () => focused, field,
        region: byId('region'), municipality: byId('municipality'), all: byId('all'), apply: byId('apply'),
        results: byId('results'), rows: byId('places')
    };
}

test('complete municipality loaded after region, selecting all adds one draft and commits only on explicit Add', async () => {
    const { toggle, region, municipality, calls, field, all, results, apply, byId, rows } = setup();
    toggle.click();
    assert.equal(municipality.disabled, true);
    region.select('Област');
    await calls[0].reply([], ['Първа', 'Втора']);
    assert.equal(municipality.disabled, false);
    assert.deepEqual(municipality.children.map(option => option.value), ['', 'Първа', 'Втора']);
    municipality.select('Втора');
    const url = new URL(calls[1].url, 'https://example.test');
    assert.equal(url.pathname, '/admin/settings/delivery/settlements');
    assert.equal(url.searchParams.get('region'), 'Област');
    assert.equal(url.searchParams.get('municipality'), 'Втора');
    assert.equal(url.searchParams.get('term'), '');
    await calls[1].reply([two, three, two]);
    assert.equal(byId('menu').hidden, false);
    assert.equal(results.children.length, 2);
    results.firstElementChild.firstElementChild.check(true);
    assert.equal(all.indeterminate, true);
    all.check(true);
    assert.equal(byId('selected').textContent, 2);
    assert.equal(field.value, '');
    let blocked = false;
    field.form.submit({ preventDefault() { blocked = true; } });
    assert.ok(blocked);
    apply.click();
    assert.equal(field.value, '01234,03456');
    assert.equal(rows.children.length, 2);
    assert.equal(byId('empty').hidden, true);
    toggle.click();
    assert.equal(region.value, '');
    assert.equal(municipality.value, '');
    assert.equal(byId('selected').textContent, 0);
});

test('same names display context, preserve leading zeroes, skip saved places and remove by code', async () => {
    const { search, calls, results, field, rows, picker, byId, apply } = setup();
    search('Село');
    assert.equal(new URL(calls[0].url, 'https://example.test').searchParams.get('term'), 'Село');
    await calls[0].reply([one, two]);
    assert.deepEqual(results.children.map(label => label.lastElementChild.textContent), ['с. Село', 'с. Село']);
    assert.deepEqual(results.children.map(label => label.lastElementChild.firstElementChild.textContent),
        ['общ. Първа, обл. Област', 'общ. Втора, обл. Област']);
    results.firstElementChild.firstElementChild.check(true);
    apply.click();
    assert.equal(field.value, '54321');
    assert.equal(picker.hidden, true);
    search('Село');
    await calls[1].reply([one, two]);
    assert.equal(results.children.length, 1);
    results.firstElementChild.firstElementChild.check(true);
    apply.click();
    assert.equal(field.value, '01234,54321');
    assert.equal(rows.firstElementChild.children[1].textContent, two.municipality);
    search('Село');
    await calls[2].reply([one, two]);
    assert.equal(results.children.length, 0);
    assert.match(byId('status').textContent, /вече са добавени/);
    byId('add').click();
    rows.click({ target: rows.firstElementChild.lastElementChild.firstElementChild });
    assert.equal(field.value, '54321');
    rows.click({ target: rows.firstElementChild.lastElementChild.firstElementChild });
    assert.equal(field.value, '');
    assert.equal(byId('empty').hidden, false);
});

test('select all affects only filtered results, and reset and cancel discard staged changes', async () => {
    const { search, calls, field, all, toggle, results, apply, byId } = setup();
    search('Село');
    await calls[0].reply([one, two]);
    all.check(true);
    search('01234');
    await calls[1].reply([two]);
    assert.equal(all.checked, true);
    assert.equal(results.firstElementChild.firstElementChild.checked, true);
    all.check(false);
    assert.equal(byId('selected').textContent, 1);
    assert.match(byId('outside').textContent, /1 извън/);
    byId('reset').click();
    assert.equal(apply.disabled, true);
    all.check(true);
    toggle.click();
    assert.equal(field.value, '');
    assert.equal(byId('selected').textContent, 0);
});

test('stale or cancelled directory responses cannot reappear after changing region, typing or closing', async () => {
    const { search, calls, results, toggle, region, municipality } = setup();
    search('С');
    assert.equal(calls.length, 0);
    region.select('Първа');
    region.select('Втора');
    await calls[1].reply([], ['Втора']);
    await calls[0].reply([], ['Първа']);
    assert.equal(municipality.lastElementChild.value, 'Втора');
    search('Се');
    search('Село');
    assert.equal(calls[2].signal.aborted, true);
    await calls[3].reply([two]);
    await calls[2].reply([one]);
    assert.deepEqual(results.children.map(label => label.firstElementChild.value), ['01234']);
    search('Села');
    toggle.click();
    await calls[4].reply([one]);
    assert.equal(results.children.length, 0);
});

test('keyboard navigation, dropdown collapse and failed searches do not create an unselected destination', async () => {
    const { search, calls, results, picker, toggle, field, query, focused, byId, all } = setup();
    search('Се');
    await calls[0].reply([two]);
    picker.keydown({ key: 'ArrowDown', target: query, preventDefault() {} });
    assert.equal(focused(), all);
    picker.keydown({ key: 'Escape', preventDefault() {} });
    assert.equal(focused(), query);
    assert.equal(byId('menu').hidden, true);
    byId('dropdown').click();
    assert.equal(byId('menu').hidden, false);
    byId('dropdown').click();
    picker.keydown({ key: 'Escape', preventDefault() {} });
    assert.equal(focused(), toggle);
    search('Се');
    await calls[1].reply([], [], false);
    assert.match(byId('status').textContent, /Неуспешно/);
    assert.equal(results.children.length, 0);
    assert.equal(field.value, '');
});
