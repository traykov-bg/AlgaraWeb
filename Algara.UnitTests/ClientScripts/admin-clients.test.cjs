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
    const pending = [], requests = [];
    let task, finalUrl;
    vm.runInNewContext(script('admin-client-search.js'), {
        document: { querySelector: key => key === '[data-client-search]' ? form : list },
        URL, URLSearchParams, Event, AbortController,
        FormData: class { constructor() { return [['search', input.value], ['staff', 'true']]; } },
        DOMParser: class { parseFromString(value) { return { querySelector: () => ({ children: [value] }) }; } },
        setTimeout(callback) { task = callback; }, clearTimeout() {},
        history: { replaceState(_state, _title, url) { finalUrl = new URL(url); } },
        fetch: (_, options) => {
            requests.push(options);
            return new Promise(resolve => pending.push(value => resolve({ ok: true, text: () => value })));
        }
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
    assert.equal(requests[0].headers['X-Algara-Directory'], 'results');
    assert.notEqual(requests[0].signal?.aborted, true);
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

test('kind filter refreshes group counts and links while keeping the expanded tree intact', async () => {
    const kind = { ...element(), value: 'firm' };
    const count = { textContent: '8' };
    const row = { dataset: { group: '1' }, querySelector: () => count };
    const link = { href: 'https://test.local/admin/partners?groupN=1&companyPartnerN=7' };
    const move = {
        ...element(), dataset: {}, querySelector: () => null,
        querySelectorAll: selector => selector === '[data-group]' ? [row] : [link]
    };
    const form = {
        ...element(), action: 'https://test.local/admin/partners',
        elements: { kind, search: { value: '' } },
        closest: () => move, querySelectorAll: () => [],
        dispatchEvent(event) { this.events[event.type](event); }
    };
    const results = { ...element(), replaceChildren(...rows) { this.children = rows; }, dispatchEvent() {} };
    const source = {
        dataset: { moveScope: '/admin/partners?kind=firm' },
        querySelectorAll: () => [{ dataset: { group: '1' }, querySelector: () => ({ textContent: '2' }) }]
    };
    let task;
    vm.runInNewContext(script('admin-client-search.js'), {
        document: { querySelector: key => key === '[data-client-search]' ? form : results },
        URL, URLSearchParams, Event, AbortController,
        FormData: class { constructor() { return [['search', ''], ['kind', kind.value]]; } },
        DOMParser: class { parseFromString() { return {
            querySelector: key => key === '[data-client-results]' ? { children: ['filtered'] } : source
        }; } },
        setTimeout(callback) { task = callback; }, clearTimeout() {},
        history: { replaceState() {} },
        fetch: async () => ({ ok: true, text: async () => '' })
    });
    kind.events.input();
    await task();
    assert.deepEqual(results.children, ['filtered']);
    assert.equal(count.textContent, '2');
    assert.equal(move.dataset.moveScope, source.dataset.moveScope);
    assert.equal(new URL(link.href).searchParams.get('kind'), 'firm');
    assert.equal(new URL(link.href).searchParams.get('groupN'), '1');
    assert.equal(new URL(link.href).searchParams.has('companyPartnerN'), false);
});

function partnerSearch(respond = async url => ({ ok: true, text: async () => url.searchParams }), groupN = '7') {
    const all = { ...element(), checked: false };
    const kind = { ...element(), value: '' };
    const active = { value: '' };
    const tree = { dispatchEvent(event) { this.revealed = event.detail; } };
    const tools = { hidden: false };
    const mode = { checked: false };
    const move = {
        ...element(), querySelectorAll: () => [],
        querySelector: key => ({
            '[data-group-tools]': tools, '[data-move-mode]': mode,
            '[data-partner-tree]': tree, '[data-group="0"]': {}
        })[key]
    };
    const groupFilters = { replaceChildren(child) { this.content = child; } };
    const input = { value: '' };
    const form = {
        ...element(), action: 'https://test.local/admin/partners', elements: { all, search: input, kind, active },
        replaceChildren(group) { groupN = group; input.value = ''; },
        closest: () => move, querySelectorAll: () => [],
        querySelector: key => key === '[data-group-filters]' ? groupFilters : null
    };
    const results = {
        ...element(), marked: [],
        querySelectorAll(key) { return key === '[data-partner-link][aria-current="true"]' ? this.marked : []; },
        querySelector(key) {
            if (key === '[data-directory-page]') return { dataset: { directoryPage: this.page || '1' } };
            if (key === '[data-sites-toggle][aria-expanded="true"]' && this.expanded)
                return { dataset: { sitesToggle: this.expanded } };
        },
        replaceChildren(item) {
            if (item !== this.content || input.value !== this.query || kind.value !== this.kind) this.marked = [];
            this.content = item;
            this.query = input.value;
            this.kind = kind.value;
        },
        dispatchEvent(event) { this.detail = event.detail; }
    };
    const urls = [];
    let task;
    vm.runInNewContext(script('admin-client-search.js'), {
        document: { querySelector: key => key === '[data-client-search]' ? form : results, createElement: element },
        URL, URLSearchParams, Event, AbortController,
        CustomEvent: class extends Event {
            constructor(type, options) { super(type, options); this.detail = options.detail; }
        },
        FormData: class { constructor() {
            const formData = new URLSearchParams({ search: input.value, includeChildren: 'true' });
            if (kind.value) formData.set('kind', kind.value);
            if (active.value) formData.set('active', active.value);
            if (groupN !== null) formData.set('groupN', groupN);
            if (all.checked) formData.set('all', 'true');
            form.events.formdata({ formData });
            return formData;
        } },
        DOMParser: class { parseFromString(params) {
            const choice = params.get('all') ?? '';
            const checked = choice ? choice === 'true' : !!params.get('search')?.trim();
            const target = params.get('partnerN');
            const source = {
                dataset: { moveScope: checked ? 'all' : 'group' }, querySelectorAll: () => [],
                querySelector: key => ({
                    '[data-show-all]': { checked, dataset: { showAll: choice } },
                    '[data-partner-kind]': { value: params.get('kind') ?? '' },
                    '[data-tree-link][aria-current="page"]': { closest: () => ({ dataset: { group: '0' } }) },
                    '[data-client-search]': { children: [target ? '0' : params.get('groupN')] },
                    '[data-group-filters]': { children: [checked ? 'global filters' : 'group filters'] }
                })[key]
            };
            const list = {
                hidden: !checked && !params.has('groupN') && !target, children: [checked ? 'all' : 'group'],
                querySelector: key => target && key === `[data-partner-item="${target}"]`
            };
            return { querySelector: key => key === '[data-client-results]' ? list : source };
        } },
        setTimeout(callback) { task = callback; }, clearTimeout() {},
        history: { replaceState(_, __, url) { urls.push(new URL(url)); } },
        fetch: respond
    });
    const change = value => {
        all.checked = value;
        all.events.input({ target: all });
        return task();
    };
    const changeKind = value => {
        kind.value = value;
        kind.events.input({ target: kind });
        return task();
    };
    const type = value => {
        input.value = value;
        form.events.input({ target: input });
        return task();
    };
    const click = (selector, href = form.action) => move.events.click({
        button: 0, target: { closest: key => key === selector ? { href } : null }, preventDefault() {}
    });
    const pick = (partnerLink, siteActive) => {
        click('a[data-partner-link], [data-sites-toggle]');
        results.marked = [{ dataset: { partnerLink, siteActive }, closest: () => null }];
    };
    const clear = () => click('a[data-clear-partner-filters]');
    const next = () => click('a[data-move-page]', form.action + '?groupN=' + groupN + '&all=true&page=2');
    return { change, changeKind, type, pick, clear, next, form, input, groupFilters, all, tools, results, urls, tree };
}

test('switching off automatic results follows the marked partner even with search text left', async () => {
    const ui = partnerSearch();
    await ui.type('дре');
    ui.pick('23');
    await ui.change(false);
    const params = ui.urls.at(-1).searchParams;
    assert.equal(params.get('partnerN'), '23');
    for (const key of ['search', 'groupN', 'all']) assert.equal(params.has(key), false);
    assert.equal(ui.results.detail.target, '23');
    assert.equal(ui.tree.revealed, '0');
    assert.equal(ui.all.checked, false);
    assert.equal(ui.input.value, '');
});

test('a visible selection restored by the editor wins over the previous tree and hidden rows', async () => {
    const ui = partnerSearch();
    ui.pick('17');
    await ui.type('Мебел');
    ui.results.marked = [
        { dataset: { partnerLink: '17' }, closest: () => ({ hidden: true }) },
        { dataset: { partnerLink: '26' }, closest: () => null }
    ];
    await ui.change(false);
    assert.equal(ui.results.detail.target, '26');
    assert.equal(ui.results.detail.previous, null);
});

test('no visible list selection restores the previous tree page, expanded company and site', async () => {
    const ui = partnerSearch();
    ui.results.page = '3';
    ui.results.expanded = '15';
    ui.pick('17');
    await ui.change(true);
    await ui.next();
    assert.equal(ui.urls.at(-1).searchParams.get('page'), '2');
    await ui.type('дре');
    ui.pick('26');
    ui.results.marked[0].closest = () => ({ hidden: true });
    await ui.change(false);
    const params = ui.urls.at(-1).searchParams;
    assert.equal(params.get('groupN'), '7');
    assert.equal(params.get('page'), '3');
    assert.equal(params.has('partnerN'), false);
    assert.equal(params.has('search'), false);
    assert.equal(ui.results.detail.previous.selected, '17');
    assert.equal(ui.results.detail.previous.expanded, '15');
});

test('a search with no pick returns to the last group without selecting the first row', async () => {
    const ui = partnerSearch();
    await ui.type('др');
    await ui.change(false);
    const params = ui.urls.at(-1).searchParams;
    assert.equal(params.get('groupN'), '7');
    assert.equal(params.get('search'), 'др');
    assert.equal(params.has('partnerN'), false);
    assert.equal(ui.results.detail.previous.selected, undefined);
    assert.equal(ui.all.checked, false);
});

test('switching off manual show all reveals the last explicit pick and adopts its group', async () => {
    const ui = partnerSearch();
    ui.form.elements.kind.value = 'person';
    await ui.change(true);
    ui.pick('16');
    ui.pick('17');
    await ui.change(false);
    const params = ui.urls.at(-1).searchParams;
    assert.equal(params.get('partnerN'), '17');
    for (const key of ['search', 'groupN', 'all']) assert.equal(params.has(key), false);
    assert.equal(params.get('kind'), 'person');
    assert.equal(params.get('includeChildren'), 'true');
    assert.equal(ui.tree.revealed, '0');
    assert.equal(ui.results.detail.target, '17');
    assert.equal(ui.results.hidden, false);
    assert.equal(ui.tools.hidden, false);
    assert.equal(ui.all.checked, false);
    await ui.change(true);
    await ui.change(false);
    assert.equal(ui.urls.at(-1).searchParams.get('groupN'), '0');
    assert.equal(ui.urls.at(-1).searchParams.has('partnerN'), false);
});

test('manual show all can reveal a nested site from a filtered list with no previous group', async () => {
    const ui = partnerSearch(undefined, null);
    ui.form.elements.kind.value = 'firm';
    await ui.change(true);
    await ui.type('Мебел');
    ui.pick('23', 'true');
    await ui.change(false);
    assert.equal(ui.results.detail.target, '23');
    assert.equal(ui.form.elements.kind.value, '');
    assert.equal(ui.input.value, '');
    assert.equal(ui.results.hidden, false);
});

test('changing a filter in the manual list keeps it open and forgets the old pick', async () => {
    const ui = partnerSearch();
    await ui.change(true);
    ui.pick('17');
    await ui.changeKind('firm');
    assert.equal(ui.all.checked, true);
    assert.equal(ui.urls.at(-1).searchParams.get('kind'), 'firm');
    await ui.change(false);
    assert.equal(ui.urls.at(-1).searchParams.has('partnerN'), false);
    assert.equal(ui.urls.at(-1).searchParams.get('groupN'), '7');
});

test('switching the manual list back on supersedes a pending reveal', async () => {
    const ui = partnerSearch();
    await ui.change(true);
    ui.pick('17');
    const pending = ui.change(false);
    assert.equal(ui.results.inert, true);
    await Promise.all([pending, ui.change(true)]);
    assert.equal(ui.urls.at(-1).searchParams.get('all'), 'true');
    assert.equal(ui.urls.at(-1).searchParams.has('partnerN'), false);
    assert.equal(ui.tree.revealed, undefined);
    assert.equal(ui.results.inert, false);
    assert.equal(ui.tools.hidden, true);
    await ui.change(false);
    assert.equal(ui.results.detail.target, '17');
});

test('clearing after a pick reveals the last chosen result in its own group and keeps compatible filters', async () => {
    const ui = partnerSearch();
    ui.form.elements.kind.value = 'person';
    await ui.type('Ателие 35');
    ui.pick('16');
    ui.pick('17');
    await ui.type('Ателие');
    await ui.type('');
    const params = ui.urls.at(-1).searchParams;
    assert.equal(params.get('partnerN'), '17');
    for (const key of ['search', 'groupN', 'all']) assert.equal(params.has(key), false);
    assert.equal(params.get('includeChildren'), 'true');
    assert.equal(params.get('kind'), 'person');
    assert.equal(ui.tree.revealed, '0');
    assert.equal(ui.all.checked, false);
    assert.equal(ui.tools.hidden, false);
    assert.equal(ui.results.inert, false);
    assert.equal(ui.results.detail.target, '17');
    assert.equal(ui.results.detail.owner, undefined);
    await ui.type('Друго');
    await ui.type('');
    assert.equal(ui.urls.at(-1).searchParams.get('groupN'), '0');
    assert.equal(ui.urls.at(-1).searchParams.has('partnerN'), false);
});

test('clearing a company search can reveal its nested site even if company filters exclude it', async () => {
    const ui = partnerSearch();
    ui.form.elements.kind.value = 'firm';
    ui.form.elements.active.value = 'true';
    await ui.type('Мебел');
    ui.pick('23', 'false');
    await ui.type('');
    const params = ui.urls.at(-1).searchParams;
    assert.equal(params.get('partnerN'), '23');
    assert.equal(params.has('kind'), false);
    assert.equal(params.has('active'), false);
    assert.equal(ui.form.elements.kind.value, '');
    assert.equal(ui.results.detail.target, '23');
});

test('clear filters follows the selected result even in manual list mode, while a different search forgets it', async () => {
    const ui = partnerSearch();
    await ui.change(true);
    await ui.type('дре');
    ui.pick('24');
    await ui.clear();
    assert.equal(ui.urls.at(-1).search, '?partnerN=24');
    assert.equal(ui.all.checked, false);
    assert.equal(ui.input.value, '');
    await ui.type('дре');
    ui.pick('24');
    await ui.type('Мебел');
    await ui.type('');
    assert.equal(ui.urls.at(-1).searchParams.has('partnerN'), false);
});

test('a later search supersedes an in-flight reveal and a filter change discards an outdated pick', async () => {
    const ui = partnerSearch();
    await ui.type('Ателие');
    ui.pick('17');
    const reveal = ui.type('');
    assert.equal(ui.results.inert, true);
    await Promise.all([reveal, ui.type('дре')]);
    assert.equal(ui.tree.revealed, undefined);
    assert.equal(ui.results.inert, false);
    assert.equal(ui.results.content, 'all');
    ui.pick('15');
    await ui.change(false);
    await ui.type('');
    assert.equal(ui.urls.at(-1).searchParams.has('partnerN'), false);
});

test('partner search requests just the directory and ignores late responses and errors without aborting SQL', async () => {
    const requests = [];
    const ui = partnerSearch((url, options) => new Promise((resolve, reject) => {
        requests.push({ options, finish: () => resolve({ ok: true, text: async () => url.searchParams }), reject });
    }));
    const first = ui.type('д');
    const second = ui.type('др');
    const latest = ui.type('дре');
    for (const { options } of requests) {
        assert.equal(options.headers['X-Algara-Directory'], 'results');
        assert.equal(options.cache, 'no-store');
        assert.notEqual(options.signal?.aborted, true);
    }
    requests[1].reject(new Error('late response'));
    await second;
    assert.equal(ui.results.attributes['aria-busy'], 'true');
    assert.equal(ui.results.content, undefined);
    requests[2].finish();
    await latest;
    requests[0].finish();
    await first;
    assert.equal(ui.urls.length, 1);
    assert.equal(ui.urls[0].searchParams.get('search'), 'дре');
    assert.equal(ui.results.content, 'all');
    assert.equal(ui.results.attributes['aria-busy'], undefined);
    const failed = ui.type('дребно');
    requests[3].reject(new Error('network error'));
    await failed;
    assert.equal(ui.results.content.attributes.role, 'alert');
    assert.match(ui.results.content.textContent, /Грешка при търсенето/);
    assert.equal(ui.results.attributes['aria-busy'], undefined);
});

test('show all refreshes the list without losing the group, filters or the latest switch state', async () => {
    const { change, groupFilters, tools, results, urls } = partnerSearch();
    await change(true);
    assert.equal(tools.hidden, true);
    assert.equal(groupFilters.content, 'global filters');
    assert.equal(results.content, 'all');
    assert.equal(urls[0].searchParams.get('all'), 'true');
    await change(false);
    assert.equal(tools.hidden, false);
    assert.equal(groupFilters.content, 'group filters');
    assert.equal(results.content, 'group');
    assert.equal(urls[1].searchParams.has('all'), false);
    assert.equal(urls[1].searchParams.get('groupN'), '7');
    assert.equal(urls[1].searchParams.get('includeChildren'), 'true');
    await Promise.all([change(true), change(false)]);
    assert.equal(tools.hidden, false);
    assert.equal(urls.length, 3);
});

test('typing opens the full directory temporarily and keeps the original search input', async () => {
    const { type, all, tools, urls, form, input, results } = partnerSearch();
    await type('М');
    assert.equal(all.checked, true);
    assert.equal(tools.hidden, true);
    await type('Мебел ');
    assert.equal(form.elements.search, input);
    assert.equal(input.value, 'Мебел ');
    assert.equal(urls[1].searchParams.has('all'), false);
    await type('  ');
    assert.equal(all.checked, false);
    assert.equal(tools.hidden, false);
    assert.equal(results.content, 'group');
    assert.equal(urls[2].searchParams.get('groupN'), '7');
    assert.equal(urls[2].searchParams.get('includeChildren'), 'true');
    await Promise.all([type('Мебел'), type('')]);
    assert.equal(all.checked, false);
    assert.equal(tools.hidden, false);
});

test('switching off at др without a selected group hides the list even when an older др response arrives last', async () => {
    const pending = [];
    const ui = partnerSearch(url => new Promise(resolve => {
        pending.push(() => resolve({ ok: true, text: async () => url.searchParams }));
    }), null);
    const first = ui.type('др');
    pending[0]();
    await first;
    assert.equal(ui.results.hidden, false);
    assert.equal(ui.tools.hidden, true);
    const typing = ['дре', 'дреб', 'дре', 'др'].map(ui.type);
    const off = ui.change(false);
    pending[5]();
    await off;
    for (const respond of pending.slice(1, 5)) respond();
    await Promise.all(typing);
    assert.equal(ui.input.value, 'др');
    assert.equal(ui.all.checked, false);
    assert.equal(ui.tools.hidden, false);
    assert.equal(ui.results.hidden, true);
    assert.equal(ui.urls.at(-1).searchParams.has('groupN'), false);
    assert.equal(ui.urls.at(-1).searchParams.get('all'), 'false');
    assert.equal(ui.urls.at(-1).searchParams.get('search'), 'др');
});

test('manual show all survives clearing, but a manual group restriction ends with the search', async () => {
    const { type, change, all, tools, urls } = partnerSearch();
    await change(true);
    await type('София');
    await type('');
    assert.equal(all.checked, true);
    assert.equal(urls.at(-1).searchParams.get('all'), 'true');
    await change(false);
    await type('Тракия');
    await change(false);
    await type('Тракия 1');
    assert.equal(urls.at(-1).searchParams.get('all'), 'false');
    assert.equal(tools.hidden, false);
    await type('');
    await type('Ново търсене');
    assert.equal(all.checked, true);
    assert.equal(urls.at(-1).searchParams.has('all'), false);
});
