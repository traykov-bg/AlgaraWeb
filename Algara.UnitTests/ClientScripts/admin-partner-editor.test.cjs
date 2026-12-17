const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
const test = require('node:test');

const source = fs.readFileSync(path.join(__dirname, '../../Algara.Web/wwwroot/js/admin-partner-editor.js'), 'utf8');

function node(props = {}) {
    return {
        events: {}, attrs: {}, dataset: {},
        addEventListener(name, fn) { this.events[name] = fn; },
        setAttribute(name, value) { this.attrs[name] = value; },
        removeAttribute(name) { delete this.attrs[name]; },
        matches(selector) { return selector === ':disabled' && this.disabled; },
        querySelector() { return null; },
        ...props
    };
}

function editor({ titular = false, locked = false, saved = true, invalid = false } = {}) {
    const status = node();
    const save = node();
    const flag = node({ type: 'checkbox', name: 'IsCompany', checked: titular });
    const check = node({ type: 'checkbox', name: 'ConfirmCompanyRemoval', checked: false });
    const confirmation = node({ querySelector: () => check });
    const choice = node({ querySelector: () => flag });
    const owner = node({
        name: 'CompanyPartnerN', value: titular ? '' : '15',
        add(option) { if (option.selected) this.value = option.value; }
    });
    const country = node({ name: 'CountryCode', value: titular ? 'BG' : '' });
    const fields = node({ querySelector: () => country });
    country.matches = selector => selector === ':disabled' && fields.disabled;
    const order = node({
        href: '/admin/orders/create?partnerN=16',
        removeAttribute(key) { delete this[key]; delete this.attrs[key]; }
    });
    const name = node({ name: 'SiteName', value: 'София' });
    const version = node({ type: 'hidden', name: 'RowVersion', value: 'a' });
    const form = node({
        elements: [name, flag, owner, country, check, version],
        querySelector: key => ({
            '[data-titular-choice]': locked ? null : choice, '[data-company-choice]': locked ? null : owner,
            '[data-company-fields]': fields, '[data-confirm-removal]': titular ? confirmation : null,
            '.partner-dirty': status, '[type="submit"]': save, '.validation-summary-errors': invalid ? {} : null
        })[key]
    });
    const sheet = node({
        dataset: { partnerPage: saved ? '16' : '' },
        querySelector: key => key === '[data-partner-order]' ? order : key === '[data-partner-edit]' ? form : null
    });
    const document = node({ querySelector: key => key === '[data-partner-page]' ? sheet : null });
    class Option {
        constructor(text, value, _, selected) { Object.assign(this, { text, value, selected }); }
    }
    vm.runInNewContext(source, { document, window: node(), Option });
    const change = value => { owner.value = value; owner.events.change(); form.events.change(); };
    return { change, flag, choice, check, confirmation, owner, country, fields, status, save, order, version, name, form };
}

test('titular selector posts only IsCompany for self and restores a site without registration fields', () => {
    const ui = editor();
    assert.equal(ui.choice.hidden, true);
    assert.equal(ui.fields.disabled, true);
    assert.equal(ui.owner.value, '15');
    ui.change('self');
    assert.equal(ui.flag.checked, true);
    assert.equal(ui.owner.name, '');
    assert.equal(ui.country.value, 'BG');
    assert.equal(ui.country.required, true);
    assert.equal(ui.fields.hidden, false);
    assert.equal(ui.fields.disabled, false);
    ui.change('');
    assert.equal(ui.flag.checked, false);
    assert.equal(ui.owner.name, 'CompanyPartnerN');
    assert.equal(ui.fields.disabled, true);
    assert.equal(ui.country.required, false);
    ui.change('15');
    assert.equal(ui.save.disabled, true);
});

test('demotion requires fresh confirmation and retaining the title resets the decision', () => {
    const ui = editor({ titular: true });
    assert.equal(ui.owner.value, 'self');
    assert.equal(ui.confirmation.hidden, true);
    ui.change('28');
    assert.equal(ui.confirmation.hidden, false);
    assert.equal(ui.check.required, true);
    ui.check.checked = true;
    ui.change('self');
    assert.equal(ui.check.checked, false);
    assert.equal(ui.check.disabled, true);
    ui.change('');
    assert.equal(ui.check.checked, false);
    assert.equal(ui.check.required, true);
});

test('a locked titular never receives a replacement company selector', () => {
    const ui = editor({ titular: true, locked: true });
    assert.equal(ui.owner.events.change, undefined);
    assert.equal(ui.fields.disabled, undefined);
    assert.equal(ui.flag.checked, true);
});

test('dirty drafts block new orders and ignore independent payment version changes', () => {
    const ui = editor();
    const href = ui.order.href;
    assert.equal(ui.save.disabled, true);
    ui.version.value = 'b';
    ui.form.events.input();
    assert.equal(ui.save.disabled, true);
    ui.name.value = 'Тракия';
    ui.form.events.input();
    assert.equal(ui.save.disabled, false);
    assert.equal(ui.order.href, undefined);
    assert.equal(ui.order.attrs['aria-disabled'], 'true');
    assert.equal(ui.status.hidden, false);
    ui.name.value = 'София';
    ui.form.events.input();
    assert.equal(ui.save.disabled, true);
    assert.equal(ui.order.href, href);
    assert.equal(ui.order.attrs['aria-disabled'], undefined);
    assert.equal(ui.status.hidden, true);
});

test('new and previously rejected forms can be submitted without an additional edit', () => {
    assert.equal(editor({ saved: false }).save.disabled, false);
    assert.equal(editor({ invalid: true }).save.disabled, false);
});

function directory({ groupsOnly = false, groupSelected = false, showAll = false } = {}) {
    const first = node({ dataset: { partnerLink: '17' }, closest: () => null, href: 'https://test.local/admin/partners/17/edit' });
    const results = node({ hidden: groupsOnly, querySelectorAll: key => key === '[data-partner-link]' ? [first] : [] });
    const mode = node({ checked: false });
    const group = node({ append() { results.container = 'group'; }, getBoundingClientRect: () => ({ top: 10 }) });
    const slot = node({ append() { results.container = 'all'; } });
    const link = node({
        closest: () => group, focus() { this.focused = true; },
        scrollIntoView() { this.scrolled = true; }
    });
    const all = node({ checked: showAll, focus() { this.focused = true; } });
    const tree = node({ scrollTop: 0, getBoundingClientRect: () => ({ top: 0 }) });
    const panel = node({ before() {}, replaceChildren(...children) { this.children = children; } });
    const page = node({ querySelector: key => ({
        '[data-client-results]': results, '[data-partner-panel]': panel, '[data-move-mode]': mode,
        '[data-all-slot]': slot, '[data-partner-kind]': node(), '[data-partner-tree]': tree,
        '[data-tree-link][aria-current="page"]': groupSelected ? link : null,
        '[data-show-all]': all
    })[key] });
    const document = node({ querySelector: key => key === '[data-partner-move]' ? page : null });
    const history = { replaceState(state) { this.state = state; } };
    const requests = [];
    vm.runInNewContext(source, {
        document, window: node(), history, URL, AbortController,
        fetch: url => { requests.push(url); return new Promise(() => {}); }
    });
    return { link, all, results, mode, first, panel, requests, history };
}

test('opening a populated group keeps focus on its folder and never fetches the first editor', () => {
    const ui = directory({ groupSelected: true });
    assert.equal(ui.link.focused, true);
    assert.equal(ui.results.hidden, false);
    assert.equal(ui.first.attrs['aria-current'], undefined);
    assert.equal(ui.history.state.partnerDirectory.selected, undefined);
    ui.results.events['client-refresh']({});
    assert.deepEqual(ui.requests, []);
});

test('the initial tree hides the all list except for move mode or a global search', () => {
    const ui = directory({ groupsOnly: true });
    assert.equal(ui.results.hidden, true);
    assert.equal(ui.all.checked, false);
    ui.mode.checked = true;
    ui.mode.events.change();
    assert.equal(ui.all.disabled, true);
    assert.equal(ui.results.hidden, false);
    ui.mode.checked = false;
    ui.mode.events.change();
    assert.equal(ui.all.disabled, false);
    assert.equal(ui.results.hidden, true);
    ui.all.checked = true;
    ui.results.hidden = false;
    ui.results.events['client-refresh']({});
    assert.equal(ui.results.hidden, false);
    assert.equal(ui.results.container, 'all');
    ui.all.checked = false;
    ui.results.hidden = true;
    ui.results.events['client-refresh']({});
    assert.equal(ui.results.hidden, true);
    assert.deepEqual(ui.requests, []);
});

test('show all uses the separate list and returns to the selected group without opening a partner', () => {
    const ui = directory({ groupSelected: true, showAll: true });
    assert.equal(ui.all.focused, true);
    assert.equal(ui.link.focused, undefined);
    assert.equal(ui.results.container, 'all');
    assert.equal(ui.results.hidden, false);
    ui.all.checked = false;
    ui.results.events['client-refresh']({ detail: { previous: {} } });
    assert.equal(ui.results.container, 'group');
    assert.equal(ui.link.focused, true);
    assert.equal(ui.link.scrolled, true);
    assert.equal(ui.first.attrs['aria-current'], undefined);
    assert.deepEqual(ui.requests, []);
});

test('returning to a saved tree row marks it immediately while its editor is loading', () => {
    const ui = directory({ groupSelected: true, showAll: true });
    ui.first.focus = () => { ui.first.focused = true; };
    ui.first.scrollIntoView = () => { ui.first.scrolled = true; };
    ui.all.checked = false;
    ui.results.events['client-refresh']({ detail: { previous: { selected: '17' } } });
    assert.equal(ui.first.attrs['aria-current'], 'true');
    assert.equal(ui.first.focused, true);
    assert.equal(ui.first.scrolled, true);
    assert.equal(ui.requests.length, 1);
    ui.results.events['client-refresh']({ detail: { target: '17' } });
    assert.equal(ui.requests.length, 1);
});

test('expansion suppresses duplicate rows, preserves the group and restores direct records for moves', () => {
    const toggle = node({
        dataset: { sitesToggle: '15' },
        getAttribute: () => 'sites',
        closest: key => key === '[data-sites-toggle]' ? toggle : null
    });
    const children = node();
    const mode = node({ checked: false });
    const kind = node();
    const firm = node({ dataset: { owner: '' } });
    const site = node({ dataset: { owner: '15' } });
    const other = node({ dataset: { owner: '22' } });
    const results = node({ querySelectorAll: key =>
        key === '[data-owner]' ? [firm, site, other] : key === '[data-sites-toggle]' ? [toggle] : []
    });
    let container;
    const slot = node({ append() { container = 'group'; } });
    const panel = node({ before() { container = 'move'; }, replaceChildren() {} });
    const page = node({ querySelector: key => ({
        '[data-client-results]': results, '[data-partner-panel]': panel, '[data-move-mode]': mode,
        '[data-all-slot]': slot, '[data-partner-kind]': kind
    })[key] });
    const document = node({
        querySelector: key => key === '[data-partner-move]' ? page : null,
        getElementById: () => children
    });
    const history = { replaceState(state) { this.state = state; } };
    vm.runInNewContext(source, { document, window: node(), history });
    assert.equal(container, 'group');
    page.events.click({ target: toggle, button: 0 });
    assert.equal(toggle.attrs['aria-expanded'], 'true');
    assert.equal(history.state.partnerDirectory.expanded, '15');
    assert.equal(children.hidden, false);
    assert.equal(site.hidden, true);
    assert.equal(other.hidden, false);
    assert.equal(firm.hidden, false);
    mode.checked = true;
    mode.events.change();
    assert.equal(container, 'move');
    assert.equal(kind.disabled, true);
    assert.equal(panel.hidden, true);
    assert.equal(children.hidden, true);
    assert.equal(site.hidden, false);
    assert.equal(toggle.hidden, true);
    mode.checked = false;
    mode.events.change();
    assert.equal(container, 'group');
    assert.equal(kind.disabled, false);
    assert.equal(toggle.hidden, false);
    assert.equal(toggle.attrs['aria-expanded'], 'false');
});

test('switching from a site to its owner moves the results, expands and focuses the exact row', async () => {
    const makeLink = id => node({
        dataset: { partnerLink: id }, href: 'https://test.local/admin/partners/' + id + '/edit',
        closest: () => null, focus() { this.focused = true; }, scrollIntoView() { this.scrolled = true; }
    });
    const owner = makeLink('15'), first = makeLink('1');
    let rows = [], selected, sheet, container;
    const toggle = node({ dataset: { sitesToggle: '15' }, getAttribute: () => 'sites' });
    const children = node({ hidden: true });
    const results = node({ querySelectorAll: key =>
        key === '[data-partner-link]' ? rows : key === '[data-sites-toggle]' && rows.length ? [toggle] : []
    });
    const slot = node({ append() { container = 'all'; } });
    const group = node({ append() { container = 'owner'; } });
    const panel = node({
        querySelector: key => key === '[data-partner-page]' ? sheet : null,
        replaceChildren(value) { sheet = value; }, dispatchEvent() {}
    });
    const page = node({ querySelector: key => ({
        '[data-client-results]': results, '[data-partner-panel]': panel, '[data-all-slot]': slot,
        '[data-partner-kind]': node(), '[data-tree-link][aria-current="page"]': selected
    })[key] });
    const history = { replaceState(state) { this.state = state; } };
    const document = node({ querySelector: key => key === '[data-partner-move]' ? page : null, getElementById: () => children });
    vm.runInNewContext(source, {
        document, window: node(), history, URL, AbortController, Event,
        fetch: async url => ({ ok: url.href === owner.href, text: async () => '' }),
        DOMParser: class { parseFromString() { return { querySelector: () => node({ dataset: { partnerPage: '15' } }) }; } }
    });
    assert.equal(container, 'all');
    selected = { closest: () => group };
    rows = [first, owner];
    results.events['client-refresh']({ detail: { owner: '15' } });
    await new Promise(resolve => setImmediate(resolve));
    assert.equal(container, 'owner');
    assert.equal(owner.focused, true);
    assert.equal(owner.scrolled, true);
    assert.equal(owner.attrs['aria-current'], 'true');
    assert.equal(first.attrs['aria-current'], undefined);
    assert.equal(children.hidden, false);
    assert.equal(history.state.partnerDirectory.selected, '15');
    assert.equal(history.state.partnerDirectory.expanded, '15');

    // Returning from search should focus the new row without reloading the editor.
    const originalSheet = sheet;
    const revealed = makeLink('15');
    rows = [first, revealed];
    results.events['client-refresh']({ detail: { target: '15' } });
    await new Promise(resolve => setImmediate(resolve));
    assert.equal(revealed.focused, true);
    assert.equal(revealed.scrolled, true);
    assert.equal(revealed.attrs['aria-current'], 'true');
    assert.equal(children.hidden, true);
    assert.equal(sheet, originalSheet);
    assert.equal(history.state.partnerDirectory.selected, '15');
    assert.equal(history.state.partnerDirectory.expanded, '');
});
