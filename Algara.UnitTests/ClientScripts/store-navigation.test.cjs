const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
const test = require('node:test');

const source = fs.readFileSync(path.join(__dirname, '../../Algara.Web/wwwroot/js/site.js'), 'utf8');

function setup() {
    const handlers = {};
    const requests = [];
    let active;
    const input = {
        addEventListener(type, fn) { handlers[type] = fn; },
        closest() { return { contains: target => target === input || links.includes(target) }; },
        focus() { active = input; handlers.focus.call(input); }
    };
    const links = Array.from({ length: 3 }, () => ({ focus() { active = this; } }));
    const dropdown = {
        innerHTML: '',
        classList: { add() {}, remove() {} },
        contains: target => links.includes(target),
        querySelectorAll: selector => selector === 'a' ? links : []
    };
    const elements = { algaraSearchInput: input, algaraSearchDropdown: dropdown, algaraSearchForm: {} };
    vm.runInNewContext(source, {
        document: {
            documentElement: { lang: 'bg' },
            getElementById: id => elements[id],
            addEventListener(type, fn) { handlers[type] = fn; }
        },
        clearTimeout() {},
        setTimeout: fn => fn(),
        fetch: url => new Promise(resolve => requests.push({ url, resolve })),
        Intl
    });
    return {
        requests, dropdown, links, input,
        type(text) {
            active = input;
            input.value = text;
            handlers.input.call(input);
        },
        async resolve(i, ...names) {
            requests[i].resolve({ ok: true, json: () => names.map((name, n) => ({
                name, url: '/Product/Detail?n=' + n, price: 99
            })) });
            await new Promise(resolve => setImmediate(resolve));
        },
        key(key) {
            let prevented = false;
            handlers.keydown({ key, target: active, preventDefault() { prevented = true; } });
            return { active, prevented };
        },
        focusOutside() { handlers.focusin({ target: {} }); }
    };
}

test('new search results survive a late response from an earlier query', async () => {
    const page = setup();
    page.type('00');
    page.type('0012');
    assert.equal(page.requests[1].url, '/Product/Search?q=0012');
    await page.resolve(1, 'Current');
    await page.resolve(0, 'Stale');
    assert.match(page.dropdown.innerHTML, /Current/);
    assert.doesNotMatch(page.dropdown.innerHTML, /Stale/);
});

test('a late response cannot reopen dismissed or cleared search results', async () => {
    const page = setup();
    page.type('di');
    page.focusOutside();
    await page.resolve(0, 'Outside');
    assert.equal(page.dropdown.innerHTML, '');
    page.type('div');
    page.type('d');
    await page.resolve(1, 'Cleared');
    assert.equal(page.dropdown.innerHTML, '');
    page.type('desk');
    page.key('Escape');
    await page.resolve(2, 'Dismissed');
    assert.equal(page.dropdown.innerHTML, '');
});

test('arrow keys navigate the links, Enter stays native and Escape restores input focus', async () => {
    const page = setup();
    page.type('chair');
    await page.resolve(0, 'Chair A', 'Chair B');
    assert.equal(page.key('Enter').prevented, false);
    assert.equal(page.key('ArrowDown').active, page.links[0]);
    assert.equal(page.key('Enter').prevented, false);
    assert.equal(page.key('ArrowDown').active, page.links[1]);
    assert.equal(page.key('ArrowDown').active, page.links[2]);
    assert.equal(page.key('ArrowDown').active, page.input);
    assert.equal(page.key('ArrowUp').active, page.links[2]);
    assert.deepEqual(page.key('Escape'), { active: page.input, prevented: true });
    assert.equal(page.dropdown.innerHTML, '');
    assert.equal(page.requests.length, 1);
});

test('highlighting handles literal punctuation and escapes product titles without splitting entities', async () => {
    const page = setup();
    page.type('amp');
    await page.resolve(0, 'Lamp & <shade>');
    assert.match(page.dropdown.innerHTML, /L<strong>amp<\/strong> &amp; &lt;shade&gt;/);
    page.type('[x]');
    await page.resolve(1, 'Chair [X]');
    assert.match(page.dropdown.innerHTML, /Chair <strong>\[X\]<\/strong>/);
});

test('language changes move the live search form and its sibling results together', () => {
    const search = (label) => {
        const input = {
            placeholder: label, getAttribute: () => label, setAttribute(name, value) { this[name] = value; }
        };
        const wrapper = { dropdown: {}, replaceWith(current) { this.moved = current; } };
        return {
            dataset: { searchAllLabel: label }, input, wrapper,
            closest: s => s === '.algara-search-wrapper' ? wrapper : null,
            querySelector: () => input
        };
    };
    const page = (lang, label) => {
        const form = search(label);
        return {
            form, documentElement: { lang },
            getElementById: id => id === 'algaraSearchForm' ? form : null,
            querySelector: () => ({ replaceWith() {} })
        };
    };
    const document = page('bg', 'Търси'), next = page('en', 'Search');
    const context = { document };
    vm.runInNewContext(source, context);
    context.algaraTranslateNavigation(next);
    assert.equal(next.form.wrapper.moved, document.form.wrapper);
    assert.equal(next.form.wrapper.moved.dropdown, document.form.wrapper.dropdown);
    assert.equal(document.form.input.placeholder, 'Search');
    assert.equal(document.form.input['aria-label'], 'Search');
    assert.equal(document.form.dataset.searchAllLabel, 'Search');
    assert.equal(document.documentElement.lang, 'en');
});
