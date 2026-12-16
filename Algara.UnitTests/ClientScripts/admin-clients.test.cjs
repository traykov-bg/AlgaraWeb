const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
const test = require('node:test');

function script(name) {
    return fs.readFileSync(path.join(__dirname, '../../Algara.Web/wwwroot/js', name), 'utf8');
}

function element() {
    return {
        children: [], events: {}, dataset: {}, attributes: {},
        append(...nodes) { this.children.push(...nodes); },
        addEventListener(name, fn) { this.events[name] = fn; },
        setAttribute(name, value) { this.attributes[name] = String(value); },
        getAttribute(name) { return this.attributes[name]; },
        removeAttribute(name) { delete this.attributes[name]; },
        focus() { this.focused = true; }
    };
}

function openDossier(entries, search = '', counts = {}) {
    const dossier = element();
    const sections = entries.map(key => ({ dataset: { accountTab: key, count: counts[key] } }));
    dossier.querySelector = selector => dossier.children.find(child => '#' + child.id === selector);
    dossier.querySelectorAll = selector => sections.filter(section =>
        selector === '[data-account-tab="' + section.dataset.accountTab + '"]');
    const document = {
        createElement: element,
        querySelector: selector => selector === '[data-dossier]' ? dossier : null,
        getElementById: () => null,
        addEventListener() {}
    };
    vm.runInNewContext(script('admin-users.js'), { document, URLSearchParams, location: { search, hash: '' } });
    return { tabs: dossier.children[0], panel: key => dossier.querySelector('#client-panel-' + key) };
}

test('dossier groups only permitted panels and keeps a profile draft while navigating by keyboard', () => {
    const { tabs, panel } = openDossier(['profile', 'addresses', 'profile', 'history']);
    assert.deepEqual(tabs.children.map(button => button.textContent), ['Профил', 'Адреси', 'История']);
    assert.equal(panel('profile').children.length, 2);
    assert.equal(panel('profile').hidden, false);
    assert.equal(panel('history').hidden, true);
    panel('profile').children[1].value = 'Ново име';
    tabs.events.keydown({ key: 'ArrowLeft', target: tabs.children[0], preventDefault() {} });
    assert.equal(panel('history').hidden, false);
    assert.equal(tabs.children[2].focused, true);
    assert.equal(tabs.children[2].getAttribute('aria-selected'), 'true');
    tabs.children[0].events.click();
    assert.equal(panel('profile').children[1].value, 'Ново име');
    assert.equal(panel('profile').hidden, false);
});

test('direct links open the right page without exposing a missing tab', () => {
    const linked = openDossier(['profile', 'partners'], '?partnerSearch=0123');
    assert.equal(linked.panel('partners').hidden, false);
    const restricted = openDossier(['profile'], '?orderPage=2');
    assert.equal(restricted.panel('profile').hidden, false);
    assert.equal(restricted.panel('orders'), undefined);
});

test('all seven tabs use nonzero permitted counts and independent note paging', () => {
    const { tabs, panel } = openDossier(
        ['access', 'history', 'profile', 'addresses', 'partners', 'access', 'orders', 'notes'],
        '?notePage=2', { notes: '12', addresses: '0', partners: '1', orders: '6' });
    assert.deepEqual(tabs.children.map(b => b.textContent),
        ['Профил', 'Адреси', 'Контрагенти', 'Поръчки', 'Бележки', 'Достъп', 'История']);
    assert.deepEqual(tabs.children.map(b => b.children[0]?.textContent),
        [undefined, undefined, '1', '6', '12', undefined, undefined]);
    assert.equal(panel('notes').hidden, false);
    assert.equal(panel('access').children.length, 2);
    tabs.events.keydown({ key: 'End', target: tabs.children[4], preventDefault() {} });
    assert.equal(panel('history').hidden, false);
    tabs.events.keydown({ key: 'Home', target: tabs.children[6], preventDefault() {} });
    assert.equal(panel('profile').hidden, false);
});

test('history keeps an opened entry in view when the previous entry collapses', () => {
    const { panel } = openDossier(['profile', 'history'], '?historyPage=2');
    const history = panel('history');
    assert.equal(history.hidden, false);
    const scrolls = [];
    function toggle(open, top) {
        history.events.toggle({ target: {
            open, getBoundingClientRect: () => ({ top }),
            scrollIntoView: options => scrolls.push(options.block)
        } });
    }
    toggle(false, -200);
    toggle(true, 32);
    assert.deepEqual(scrolls, []);
    toggle(true, -150);
    assert.deepEqual(scrolls, ['start']);
    history.hidden = true;
    toggle(true, -150);
    assert.equal(scrolls.length, 1);
});

test('directory search keeps the current staff filter, updates shortcuts and discards an older response', async () => {
    const link = { href: 'https://test.local/admin/users?active=false' };
    const input = { name: 'search', value: 'С' };
    const form = { ...element(), action: 'https://test.local/admin/users', elements: { search: input },
        closest: () => null, querySelectorAll: () => [link] };
    const list = { ...element(), dispatchEvent() {}, replaceChildren(...items) { this.children = items; } };
    const pending = [];
    let task, finalUrl;
    vm.runInNewContext(script('admin-client-search.js'), {
        document: { querySelector: key => key === '[data-client-search]' ? form : list },
        URL, URLSearchParams, Event, AbortController,
        FormData: class { constructor() { return [['search', input.value], ['staff', 'true']]; } },
        DOMParser: class { parseFromString(value) { return { querySelector: () => ({ children: [value] }) }; } },
        setTimeout(callback) { task = callback; }, clearTimeout() {},
        history: { replaceState(_state, _title, url) { finalUrl = new URL(url); } },
        fetch: () => new Promise(resolve => pending.push(value => resolve({ ok: true, text: () => value })))
    });
    form.events.input({ target: input });
    const first = task();
    input.value = 'София';
    form.events.input({ target: input });
    const second = task();
    pending[1]('new');
    await second;
    pending[0]('stale');
    await first;
    assert.deepEqual(list.children, ['new']);
    assert.equal(finalUrl.searchParams.get('staff'), 'true');
    assert.equal(finalUrl.searchParams.get('search'), 'София');
    assert.equal(new URL(link.href).searchParams.get('active'), 'false');
    assert.equal(new URL(link.href).searchParams.get('search'), 'София');
    assert.equal(list.attributes['aria-busy'], undefined);
});

test('filtering a large set of groups does not move the partner without explicit selection', () => {
    let input;
    const select = {
        ...element(), value: '7', id: 'GroupN', name: 'GroupN',
        options: Array.from({ length: 10 }, (_, n) => ({ value: String(n), text: 'Юг / Обект ' + n })),
        before(node) { input = node; },
        replaceChildren(...options) { this.options = options; this.value = options[0].value; }
    };
    const document = { querySelectorAll: () => [select], createElement: element };
    vm.runInNewContext(script('admin-client-drawer.js'), { document });
    input.value = 'оБЕКТ 2';
    input.events.input();
    assert.deepEqual(select.options.map(o => o.value), ['2', '7']);
    assert.equal(select.value, '7');
    select.value = '2';
    select.events.change();
    assert.equal(input.value, '');
    assert.equal(select.options.length, 10);
    assert.equal(select.value, '2');
});

async function openPaymentTerms({ draftVersion, invalid = false } = {}) {
    const main = element();
    const feedback = element();
    const version = draftVersion ? { value: draftVersion } : null;
    const summary = { textContent: 'Обичайно капаро', replaceWith(node) { this.textContent = node.textContent; } };
    const owner = {
        open: true,
        querySelector(selector) { return selector === '[data-terms-feedback]' ? feedback : version; }
    };
    const link = {
        ...element(), href: 'https://test.local/admin/partners/8/payment-terms', origin: 'https://test.local',
        isConnected: true, dataset: { termsTrigger: '8' },
        hasAttribute: key => key === 'data-terms-trigger',
        closest: key => key.startsWith('a[') ? link : owner,
        querySelector: key => key === '[data-terms-summary]' && !version ? summary : null
    };
    const input = { ...element(), scrollIntoView() {} };
    const form = {
        dataset: { clientPage: 'Условия за плащане', termsForm: '8' }, action: link.href,
        closest: () => main.children[0], prepend() {}, querySelector: () => input,
        hasAttribute: () => false
    };
    const saved = {
        dataset: { termsSaved: '8', version: 'v3' }, hasAttribute: key => key === 'data-terms-saved', prepend() {},
        querySelector: key => ({ textContent: key === '[data-terms-message]' ? 'Записано' : 'Без капаро' })
    };
    const document = {
        ...element(), querySelectorAll: () => [], querySelector: () => main,
        createElement: () => ({
            ...element(), classList: new Set(), querySelectorAll: () => [], replaceChildren(child) { this.children = [child]; },
            querySelector(key) { return key === '.client-drawer-body' ? this.children[1] : this.children[0].children[0]; },
            showModal() { this.open = true; }, close() { this.open = false; }
        })
    };
    const posts = [];
    vm.runInNewContext(script('admin-client-drawer.js'), {
        document, HTMLDialogElement: class {}, location: { origin: link.origin },
        FormData: class extends Map { constructor() { super([['Version', 'v2'], ['__RequestVerificationToken', 'token']]); } },
        DOMParser: class {
            parseFromString(content) { return { querySelectorAll: () => [], querySelector: () => content }; }
        },
        fetch: async (_url, options) => {
            if (options.method === 'POST') posts.push(options.body);
            return { ok: true, text: () => options.method === 'POST' && !invalid ? saved : form };
        }
    });
    await document.events.click({ target: link, preventDefault() {}, button: 0 });
    return {
        drawer: main.children[0], owner, link, summary, posts, version, feedback,
        submit: () => document.events.submit({ target: form, preventDefault() {} })
    };
}

test('payment terms open above the partner and refresh its summary without a second submission', async () => {
    const ui = await openPaymentTerms();
    assert.ok(ui.drawer.classList.has('client-terms-dialog'));
    assert.equal(ui.drawer.open, true);
    await Promise.all([ui.submit(), ui.submit()]);
    assert.equal(ui.posts.length, 1);
    assert.equal(ui.posts[0].get('popup'), 'true');
    assert.equal(ui.posts[0].get('__RequestVerificationToken'), 'token');
    assert.equal(ui.drawer.open, false);
    assert.equal(ui.owner.open, true);
    assert.equal(ui.link.focused, true);
    assert.equal(ui.summary.textContent, 'Без капаро');
    assert.equal(ui.feedback.textContent, 'Записано');
});

test('editing terms advances only a matching partner draft version', async () => {
    const current = await openPaymentTerms({ draftVersion: 'v2' });
    const stale = await openPaymentTerms({ draftVersion: 'v1' });
    await current.submit();
    await stale.submit();
    assert.equal(current.version.value, 'v3');
    assert.equal(stale.version.value, 'v1');
});

test('payment validation keeps the dialog open without touching the parent', async () => {
    const ui = await openPaymentTerms({ draftVersion: 'v2', invalid: true });
    await ui.submit();
    assert.equal(ui.drawer.open, true);
    assert.equal(ui.drawer.inert, false);
    assert.equal(ui.version.value, 'v2');
    assert.equal(ui.feedback.textContent, undefined);
});
