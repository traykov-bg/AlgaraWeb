const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');

const source = fs.readFileSync(path.join(__dirname, '../../Algara.Web/wwwroot/js/admin-user-access.js'), 'utf8');

function node(dataset = {}, selectors = {}) {
    return {
        dataset, attributes: {}, children: [], events: {},
        append(...items) { this.children.push(...items); },
        setAttribute(k, v) { this.attributes[k] = String(v); },
        addEventListener(k, handler) { this.events[k] = handler; },
        querySelector(selector) { return selectors[selector] || null; },
        querySelectorAll(selector) { return selectors[selector] || []; },
        focus() { this.focused = true; }
    };
}

function fixture({ active = 3, total = 12, mail = false, error = false, step, duplicate = false } = {}) {
    const api = vm.runInNewContext(source + '\nadminUserAccess;', { document: { createElement: () => node() } });
    const kind = mail ? 'emails' : 'sessions';
    const rows = Array.from({ length: total }, (_, i) => node(mail ? {} : { session: i < active ? 'active' : 'ended' }));
    const filterButtons = ['active', 'ended', 'all'].map(filter => node({ filter }));
    const filters = node({}, { '[data-filter]': filterButtons });
    const pager = node();
    pager.before = n => pager.empty = n;
    const list = node({}, {
        '[data-access-pager]': pager, '[data-session-filters]': mail ? null : filters,
        '[data-session], [data-mail-entry]': rows, '[data-filter]': mail ? [] : filterButtons
    });
    const prompts = [];
    if (step) {
        const prompt = node({ accessStep: step }, { summary: { textContent: 'Основание' }, form: node() });
        prompt.remove = () => {};
        prompts.push(prompt);
    }
    const panel = node({}, { '[data-access-list]': list, 'details[data-access-step]': prompts });
    const details = node({ accessItem: kind }, {
        summary: { childNodes: [], dataset: { title: 'История', icon: 'bi-clock' } }, '[data-access-body]': panel
    });
    details.replaceWith = button => details.button = button;
    const feedback = node(), content = node(), close = node();
    list.closest = () => content;
    feedback.replaceChildren = () => { feedback.children = []; };
    const dialog = node({}, {
        '.ca-body': content, '.ca-feedback': feedback, '[data-access-close]': close,
        '#access-heading': node(), '#access-account': node(), '.ca-head .ca-symbol': node()
    });
    dialog.isConnected = true;
    dialog.showModal = () => { dialog.open = true; };
    dialog.close = () => { dialog.open = false; };
    const overview = node({ email: 'demo@example.test' }, {
        '.ca-dialog': dialog, 'details[data-access-item]': [details]
    });
    const field = { textContent: 'Въведете основание.' };
    const summary = node({}, { li: [{ textContent: duplicate ? field.textContent : 'Данните са променени.' }] });
    const dossier = node({ name: 'Тест' }, {
        '.validation-summary-errors': error ? summary : null, '[data-client-feedback]': node(),
        '.ca-dialog .field-validation-error': [field]
    });
    api.attach(dossier, overview);
    const visible = () => rows.flatMap((row, i) => row.hidden ? [] : [i]);
    return { api, dialog, dossier, pager, visible, feedback, field, list, open: details.button.events.click,
        filter: key => filterButtons.find(b => b.dataset.filter === key).events.click() };
}

test('sessions initially show only unrevoked records, changing filters starts from the first page', () => {
    const f = fixture();
    f.open();
    assert.deepEqual(f.visible(), [0, 1, 2]);
    assert.equal(f.pager.hidden, true);
    f.filter('all');
    const [label, { children: [prev, next] }] = f.pager.children;
    assert.equal(prev.disabled, true);
    next.events.click();
    assert.deepEqual(f.visible(), [5, 6, 7, 8, 9]);
    next.events.click();
    assert.equal(label.textContent, '11 – 12 от 12');
    assert.equal(next.disabled, true);
    assert.deepEqual(f.visible(), [10, 11]);
    f.filter('ended');
    assert.deepEqual(f.visible(), [3, 4, 5, 6, 7]);
    assert.equal(f.api.capture(f.dossier).filter, 'ended');
    f.dialog.events.cancel({ preventDefault() {} });
    assert.equal(f.api.capture(f.dossier), null);
});

test('with no unrevoked sessions the history opens and the empty filter is explicit', () => {
    const f = fixture({ active: 0, total: 4 });
    f.open();
    assert.deepEqual(f.visible(), [0, 1, 2, 3]);
    f.filter('active');
    assert.equal(f.pager.empty.hidden, false);
    assert.equal(f.pager.hidden, true);
    assert.deepEqual(f.visible(), []);
    const empty = fixture({ active: 0, total: 0 });
    empty.open();
    assert.equal(empty.dialog.open, true);
});

test('mail paging is independent of session filters and shows newly sent mail on page one', () => {
    const f = fixture({ mail: true, total: 7 });
    f.open();
    f.pager.children[1].children[1].events.click();
    assert.deepEqual(f.visible(), [5, 6]);
    const updated = fixture({ mail: true, total: 8 });
    assert.equal(updated.api.resume(updated.dossier, f.api.capture(f.dossier)), true);
    assert.deepEqual(updated.visible(), [0, 1, 2, 3, 4]);
});

test('a validation error stays with the same authorized list and never opens a different action', () => {
    const f = fixture({ error: true });
    assert.equal(f.api.resume(f.dossier, { name: 'password' }), false);
    assert.equal(f.api.resume(f.dossier, { name: 'sessions', filter: 'all', start: 5 }), true);
    assert.deepEqual(f.visible(), [5, 6, 7, 8, 9]);
    assert.equal(f.feedback.children[0], f.dossier.querySelector('.validation-summary-errors'));
});

test('a failed revoke returns to its specific action and only one copy of the message is shown', () => {
    const f = fixture({ error: true, step: 'session-41', duplicate: true });
    f.api.resume(f.dossier, { name: 'sessions', step: 'session-41', filter: 'active' });
    assert.equal(f.api.capture(f.dossier).step, 'session-41');
    assert.equal(f.list.hidden, true);
    assert.equal(f.feedback.children.length, 1);
    assert.equal(f.field.hidden, true);
});

test('a stale action no longer permitted cannot be restored and unrelated validation remains visible', () => {
    const f = fixture({ error: true, mail: true, step: 'reset' });
    f.api.resume(f.dossier, { name: 'emails', step: 'confirm' });
    assert.equal(f.api.capture(f.dossier).step, null);
    assert.equal(f.list.hidden, false);
    assert.ok(!f.field.hidden);
    assert.equal(f.feedback.children.length, 1);
});
