const { test } = require('node:test');
const assert = require('node:assert/strict');
const { cents, totals, createSearch, bindActions } = require('../../Algara.Web/wwwroot/js/inquiry-editor.js');

test('currency parsing accepts dot/comma without rounding invalid precision', () => {
    assert.equal(cents(' 125,50 '), 12550);
    assert.equal(cents('125.5'), 12550);
    for (const value of ['', '-1', '1,000.00', '1e3', '0.001', '999999999.01']) assert.equal(cents(value), null);
});
test('draft totals use integer cents and include services and delivery once', () => {
    assert.deepEqual(totals([{ quantity: '3', price: '0.10' }, { quantity: '2', price: '125,50' }], ['15.15', '0'], '4.55'),
        { goods: 25130, services: 1515, delivery: 455, total: 27100, pending: false });
});
test('blank delivery is visibly pending and different from agreed free delivery', () => {
    assert.equal(totals([{ quantity: 1, price: 10 }], [], '').pending, true);
    assert.equal(totals([{ quantity: 1, price: 10 }], [], '0').pending, false);
});
test('invalid draft input never produces a misleading numeric total', () => {
    for (const quantity of ['0', '-1', '100', '1.5']) assert.equal(totals([{ quantity, price: 10 }], [], '0').total, null);
    assert.equal(totals([{ quantity: 1, price: 0 }], [], '0').total, null);
    assert.equal(totals([{ quantity: 1, price: 10 }], ['invalid'], '0').total, null);
});
test('short and overlong product searches send no requests', async () => {
    let calls = 0;
    const states = [];
    const search = createSearch(async () => { calls++; return []; }, state => states.push(state));
    await search.run(' a '); await search.run('a'.repeat(101));
    assert.equal(calls, 0); assert.deepEqual(states, ['hint', 'hint']);
});
test('older search response cannot replace results of newer search', async () => {
    const pending = [], rendered = [];
    const search = createSearch((query, signal) => new Promise(resolve => pending.push({ query, signal, resolve })), (state, rows) => rendered.push({ state, rows }));
    const first = search.run('old'); const second = search.run('new');
    assert.equal(pending[0].signal.aborted, true);
    pending[1].resolve([{ name: 'new' }]); await second;
    pending[0].resolve([{ name: 'old' }]); await first;
    assert.deepEqual(rendered.at(-1), { state: 'results', rows: [{ name: 'new' }] });
    assert.equal(rendered.filter(r => r.state === 'results').length, 1);
});
test('clearing or cancelling a query prevents stale results even when abort is ignored', async () => {
    let resolve;
    const states = [];
    const search = createSearch(() => new Promise(r => { resolve = r; }), state => states.push(state));
    const running = search.run('table'); search.cancel(); resolve([{ name: 'table' }]); await running;
    assert.deepEqual(states, ['loading']);
});
test('network failure stays in the editor and a subsequent search can retry', async () => {
    let fail = true; const states = [];
    const search = createSearch(async () => { if (fail) throw new Error('offline'); return []; }, state => states.push(state));
    await search.run('table'); fail = false; await search.run('table');
    assert.deepEqual(states, ['loading', 'error', 'loading', 'empty']);
});
test('unexpected or oversized response produces an inline error', async () => {
    for (const response of [{ login: true }, new Array(31).fill({})]) {
        const states = [];
        await createSearch(async () => response, state => states.push(state)).run('table');
        assert.equal(states.at(-1), 'error');
    }
});

function decisionForm({ existing = false, editor = true, open = false, dialog, errors, command, service, assemblyName = "Монтаж на място" } = {}) {
    const scrolls = [];
    function node(props = {}) {
        return {
            attrs: {}, events: {}, dataset: {}, children: [], classList: { remove() {} },
            addEventListener(type, cb) { this.events[type] = cb; },
            click() { this.events.click(); },
            focus(options) { this.focused = options; },
            scrollIntoView(options) { scrolls.push([this, options]); },
            setAttribute(key, value) { this.attrs[key] = value; },
            removeAttribute(key) { delete this.attrs[key]; },
            append(child) { child.remove(); this.children.push(child); child.parent = this; },
            remove() { if (this.parent) this.parent.children = this.parent.children.filter(c => c !== this); },
            replaceChildren() { this.children = []; },
            closest() { return null; },
            after(label) { this.error = label; },
            ...props
        };
    }
    const input = (name, value = '') => node({ name, value, id: name, labels: [{ textContent: name }] });
    const note = input('Note'), agreement = input('Agreement'), search = input('ProductSearch');
    const terms = input('Terms', 'Two weeks'), description = input('Description', 'Table');
    const fields = { Quantity: input('Lines[0].Quantity', '1'), UnitPrice: input('Lines[0].UnitPrice', '25'),
        CatalogUnitPrice: input('Lines[0].CatalogUnitPrice', '25'), IndividualManufacture: input('Lines[0].IndividualManufacture'),
        Comment: input('Lines[0].Comment') };
    const lines = [node({ querySelector: key => fields[key.split('"')[1]] })];
    const serviceFields = { Name: input('Services[0].Name', service?.name), Amount: input('Services[0].Amount', '19.63'),
        ServiceRole: input('Services[0].ServiceRole', service?.role || 'Other') };
    const row = node({ querySelector: key => serviceFields[key.split('"')[1]] });
    serviceFields.ServiceRole.dataset.field = 'ServiceRole';
    serviceFields.ServiceRole.closest = key => key === '[data-offer-service]' ? row : null;
    const draftFields = node(), draft = node({ open, querySelector: key => key === 'summary' ? node() : draftFields });
    const prepare = node(), collapse = node(), noteHome = node(), agreementHome = node(), reasonLink = node();
    const reason = node({ querySelector: () => note }), decision = node(), scroll = input('ScrollY');
    noteHome.append(reason); agreementHome.append(decision);
    const summaries = { draft: node({ hidden: true }), processing: node({ hidden: true }), decision: node({ hidden: true }) };
    const elements = {
        '[data-offer-editor]': editor && node({ dataset: { assemblyRole: 'Stoka.Montaj', assemblyName, noAssembly: 'not configured' } }),
        '[data-offer-draft]': editor && draft, '[data-prepare-offer]': prepare, '[data-hide-offer]': collapse,
        '[data-offer-note]': reason, '[data-note-home]': noteHome, '[data-show-reason]': reasonLink,
        '[data-offer-agreement]': decision, '[data-agreement-home]': agreementHome, '#staff-agreement': agreement,
        '[name="ScrollY"]': scroll
    };
    const form = node({
        ownerDocument: { createElement: () => node(), defaultView: {
            requestAnimationFrame: cb => cb(), scrollTo: (x, y) => scrolls.push([x, y])
        } },
        isConnected: true,
        dataset: { existingOffer: String(existing), fieldMessages: JSON.stringify({ required: 'required', agreement: 'agree',
            items: 'items', price: 'price', comment: 'comment' }), draftError: String(!!errors), lastCommand: command,
            fieldErrors: JSON.stringify(errors || {}), restoreScroll: '250' },
        elements: [note, agreement, search, terms, description, ...Object.values(fields), ...Object.values(serviceFields)],
        closest: key => key === 'dialog' ? dialog : null,
        querySelector: key => key.startsWith('[data-action-error=') ? summaries[key.split('"')[1]] : elements[key],
        querySelectorAll: key => ({ '[data-action-error]': Object.values(summaries), '[data-offer-line]': lines, '[data-offer-service]': service ? [row] : [] })[key] || []
    });
    bindActions(form);
    const submit = value => {
        let allowed = true;
        form.events.submit({ submitter: { value }, preventDefault() { allowed = false; } });
        return allowed;
    };
    return { prepare, collapse, noteHome, agreementHome, draftFields, draft, note, reason, reasonLink, agreement,
        decision, summaries, fields, scrolls, scroll, submit, serviceFields, type: target => form.events.input({ target }),
        switchRole(value) {
            serviceFields.ServiceRole.value = value;
            form.events.change({ target: serviceFields.ServiceRole });
        } };
}

test('preparing and collapsing a first offer moves the original fields in place without scrolling or losing input', () => {
    const ui = decisionForm();
    assert.equal(ui.prepare.hidden, false);
    ui.note.value = 'call';
    ui.prepare.click();
    assert.equal(ui.draft.open, true);
    assert.equal(ui.prepare.hidden, true);
    assert.deepEqual(ui.draftFields.children, [ui.reason, ui.decision]);
    assert.deepEqual(ui.collapse.focused, { preventScroll: true });
    ui.collapse.click();
    assert.equal(ui.draft.open, false);
    assert.equal(ui.reason.parent, ui.noteHome);
    assert.equal(ui.decision.parent, ui.agreementHome);
    ui.prepare.click();
    assert.equal(ui.note.value, 'call');
    assert.deepEqual(ui.scrolls, []);
});

test('missing reason and agreement block first confirmation with local errors until both are corrected', () => {
    const ui = decisionForm({ open: true });
    assert.equal(ui.submit('Complete'), false);
    assert.equal(ui.draft.open, true);
    assert.equal(ui.note.error.textContent, 'required');
    assert.equal(ui.agreement.error.textContent, 'agree');
    assert.equal(ui.summaries.draft.hidden, false);
    assert.equal(ui.note.attrs['aria-invalid'], 'true');
    assert.deepEqual(ui.scrolls, []);
    ui.note.value = 'confirmed'; ui.type(ui.note);
    assert.equal(ui.summaries.draft.children[0].textContent, 'agree');
    ui.agreement.checked = true; ui.type(ui.agreement);
    assert.equal(ui.summaries.draft.hidden, true);
    assert.equal(ui.submit('Complete'), true);
});

test('only an explicit local error link moves to an invalid field in a draft', () => {
    const ui = decisionForm({ open: true });
    ui.note.value = 'new version';
    ui.fields.UnitPrice.value = 'invalid';
    assert.equal(ui.submit('Offer'), false);
    assert.deepEqual(ui.scrolls, []);
    ui.summaries.draft.children[0].click();
    assert.deepEqual(ui.scrolls, [[ui.fields.UnitPrice, { block: 'nearest' }]]);
    ui.fields.UnitPrice.value = '26';
    assert.equal(ui.submit('Offer'), false);
    ui.fields.Comment.value = 'new price';
    assert.equal(ui.submit('Offer'), true);
});

test('an existing offer can be confirmed while an incomplete new version is still open', () => {
    const ui = decisionForm({ existing: true, open: true, dialog: { scrollTop: 612 } });
    assert.equal(ui.decision.parent, ui.agreementHome);
    ui.fields.Quantity.value = '0';
    assert.equal(ui.submit('Note'), false);
    assert.equal(ui.summaries.processing.hidden, false);
    ui.note.value = 'approved';
    assert.equal(ui.submit('Assign'), true);
    assert.equal(ui.submit('Complete'), false);
    assert.equal(ui.summaries.decision.hidden, false);
    ui.agreement.checked = true;
    assert.equal(ui.submit('Complete'), true);
    assert.equal(ui.scroll.value, '612');
    assert.equal(ui.submit('Offer'), false);
    assert.equal(ui.draft.open, true);
});

test('staff with processing controls only can validate the existing agreement without an editor', () => {
    const ui = decisionForm({ existing: true, editor: false });
    ui.note.value = 'agreed';
    assert.equal(ui.submit('Complete'), false);
    ui.agreement.checked = true;
    assert.equal(ui.submit('Complete'), true);
});

test('server errors stay next to the submission and never scroll the background behind a dialog', () => {
    const opts = { open: true, command: 'Offer', errors: { 'Lines[0].Comment': 'explain' } };
    const modal = decisionForm({ ...opts, dialog: { scrollTop: 250 } });
    assert.equal(modal.fields.Comment.error.textContent, 'explain');
    assert.equal(modal.prepare.hidden, true);
    assert.deepEqual(modal.scrolls, [[modal.summaries.draft, { block: 'nearest' }]]);
    const page = decisionForm(opts);
    assert.deepEqual(page.scrolls, [[0, 250], [page.summaries.draft, { block: 'nearest' }]]);
});

test('assembly selection fills the registered name, clears its prior error and keeps the agreed amount', () => {
    const ui = decisionForm({ open: true, service: {} });
    ui.note.value = 'phone';
    assert.equal(ui.submit('Offer'), false);
    assert.equal(ui.serviceFields.Name.error.textContent, 'required');
    ui.switchRole('Stoka.Montaj');
    assert.equal(ui.serviceFields.Name.value, 'Монтаж на място');
    assert.equal(ui.serviceFields.Name.attrs['aria-invalid'], undefined);
    assert.equal(ui.summaries.draft.hidden, true);
    assert.equal(ui.serviceFields.Amount.value, '19.63');
    assert.equal(ui.submit('Offer'), true);
    ui.switchRole('Other');
    assert.equal(ui.serviceFields.Name.value, '');
    assert.equal(ui.serviceFields.Amount.value, '19.63');
});

test('saved drafts fill only missing assembly names and manual changes survive switching either way', () => {
    const ui = decisionForm({ open: true, service: { role: 'Stoka.Montaj', name: ' ' } });
    assert.equal(ui.serviceFields.Name.value, 'Монтаж на място');
    ui.serviceFields.Name.value = 'Монтаж със специални крепежи';
    ui.type(ui.serviceFields.Name);
    ui.switchRole('Other');
    ui.switchRole('Stoka.Montaj');
    assert.equal(ui.serviceFields.Name.value, 'Монтаж със специални крепежи');
    const saved = decisionForm({ service: { name: 'Договорено име' } });
    saved.switchRole('Stoka.Montaj');
    assert.equal(saved.serviceFields.Name.value, 'Договорено име');
});

test('a missing assembly registration reports the error at the service selector', () => {
    const ui = decisionForm({ open: true, service: { role: 'Stoka.Montaj' }, assemblyName: '' });
    ui.note.value = 'phone';
    assert.equal(ui.submit('Offer'), false);
    assert.equal(ui.serviceFields.ServiceRole.error.textContent, 'not configured');
    assert.equal(ui.serviceFields.Name.value, '');
    assert.equal(ui.serviceFields.Amount.value, '19.63');
    assert.deepEqual(ui.scrolls, []);
});
