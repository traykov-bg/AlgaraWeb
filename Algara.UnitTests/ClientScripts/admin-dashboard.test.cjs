const test = require('node:test');
const assert = require('node:assert/strict');
const { readFileSync } = require('node:fs');
const { runInNewContext } = require('node:vm');

function dashboard(keys) {
    const base = 'https://example.test/shop/admin?date=2026-12-15&queue=';
    const panels = {};
    let selected = '', opened = false;
    const link = { href: base.replace('12-15', '12-22') + keys[0] + '#visits' };
    const tabs = keys.map((key, index) => {
        panels[key] = { hidden: index > 0 };
        return {
            dataset: { queue: key }, href: base + key, 'aria-current': index === 0 ? 'true' : null,
            setAttribute(name, value) { this[name] = value; }, removeAttribute(name) { delete this[name]; },
            getAttribute() { return key; }, addEventListener(event, handler) { this[event] = handler; }
        };
    });
    const opener = { click() { opened = true; } };
    const search = { hidden: true, addEventListener(event, handler) { this[event] = handler; } };
    const document = {
        querySelectorAll: selector => selector === '[data-queue]' ? tabs : [link],
        querySelector: selector => selector === '.admin-find' ? opener : search,
        getElementById: key => panels[key]
    };
    runInNewContext(readFileSync(require.resolve('../../Algara.Web/wwwroot/js/admin-dashboard.js'), 'utf8'),
        { document, URL, history: { replaceState(state, title, url) { selected = url; } } });
    return { tabs, panels, link, search, opened: () => opened, selected: () => selected };
}

test('confirmed queue survives moving between dates without losing the date or calendar anchor', () => {
    const board = dashboard(['pending', 'confirmed', 'inquiries']);
    let prevented = false;
    board.tabs[1].click({ button: 0, preventDefault() { prevented = true; } });
    assert.ok(prevented);
    assert.equal(board.panels.pending.hidden, true);
    assert.equal(board.panels.confirmed.hidden, false);
    assert.equal(board.panels.inquiries.hidden, true);
    assert.equal(board.tabs[1]['aria-current'], 'true');
    assert.equal(board.tabs[0]['aria-current'], undefined);
    assert.equal(board.link.href, 'https://example.test/shop/admin?date=2026-12-22&queue=confirmed#visits');
    assert.equal(board.selected(), board.tabs[1].href);
});

test('modified clicks retain normal browser navigation and the existing queue', () => {
    const board = dashboard(['pending', 'confirmed']);
    board.tabs[1].click({ button: 0, ctrlKey: true });
    assert.equal(board.panels.pending.hidden, false);
    assert.equal(board.selected(), '');
});

test('inquiry-only staff can use shared search without a pending queue', () => {
    const board = dashboard(['inquiries']);
    assert.equal(board.search.hidden, false);
    board.search.click();
    assert.equal(board.opened(), true);
    assert.equal(board.panels.inquiries.hidden, false);
});

function settings(kind) {
    const check = { disabled: false }, hint = { textContent: '' };
    const forms = ['a', 'b'].map(value => ({
        fields: [{ value }, { type: 'checkbox', checked: false }],
        hasAttribute(key) { return kind === key && this === forms[0]; },
        dataset: { serviceAssignments: 'Duplicate' },
        addEventListener(name, handler, capture) { this[capture ? 'capture' + name : name] = handler; },
        querySelectorAll() { return this.fields; }
    }));
    for (const form of forms) for (const field of form.fields) field.form = form;
    const listeners = {}, timers = [];
    runInNewContext(readFileSync(require.resolve('../../Algara.Web/wwwroot/js/admin-settings.js'), 'utf8'), {
        document: { querySelectorAll() { return forms; }, querySelector(key) { return key === '[data-smtp-check]' ? check : hint; } },
        window: { addEventListener(name, callback) { listeners[name] = callback; } },
        setTimeout(callback) { timers.push(callback); }
    });
    return {
        forms, check, hint, listeners,
        warns() {
            // Chrome can run queued timers before starting a full-page POST.
            for (const callback of timers.splice(0)) callback();
            const event = { preventDefault() { this.prevented = true; } };
            listeners.beforeunload(event);
            return !!event.prevented;
        }
    };
}

test('SMTP connection check requires saved settings and re-enables after undo', () => {
    const { forms: [form], check, hint } = settings('data-smtp-settings');
    form.fields[0].value = 'another server';
    form.input();
    assert.ok(check.disabled && hint.textContent);
    form.fields[0].value = 'a';
    form.change();
    assert.equal(check.disabled, false);
    assert.equal(hint.textContent, '');
});

test('service registers accept empty selections but flag a repeated product', () => {
    const { forms: [form] } = settings('data-service-assignments');
    for (const field of form.fields) field.setCustomValidity = message => field.error = message;
    form.fields[1].value = 'a';
    form.change();
    assert.equal(form.fields[1].error, 'Duplicate');
    form.fields[0].value = form.fields[1].value = '';
    form.change();
    assert.equal(form.fields[1].error, '');
});

test('leaving a settings page only warns on a real outstanding change', () => {
    const { forms, warns } = settings();
    assert.equal(warns(), false);
    forms[1].fields[1].checked = true;
    assert.equal(warns(), true);
    forms[1].fields[1].checked = false;
    assert.equal(warns(), false);
    forms[0].fields[0].value = 'edited';
    forms[0].submit({ defaultPrevented: true });
    assert.equal(warns(), true);
    forms[0].submit({});
    assert.equal(warns(), false);
});

test('return transport prices can be saved even if navigation starts in a later task', () => {
    const { forms: [form], warns } = settings();
    form.fields[0].value = '12,50';
    form.submit({ defaultPrevented: false });
    assert.equal(warns(), false);
    assert.equal(warns(), true, 'the exception applies only to the save navigation');
});

test('a later submit listener cancelling a save keeps the edits protected', () => {
    const { forms: [form], warns } = settings();
    form.fields[0].value = '15';
    const event = { defaultPrevented: false };
    form.submit(event);
    event.defaultPrevented = true;
    assert.equal(warns(), true);
});

test('new edits and restoring a page both clear a pending settings save', () => {
    const { forms: [form], listeners, warns } = settings();
    form.fields[0].value = '15';
    form.submit({});
    form.fields[0].value = '20';
    form.captureinput();
    assert.equal(warns(), true);
    form.submit({});
    listeners.pageshow();
    assert.equal(warns(), true);
});

test('saving one method warns when another row has unsaved edits', () => {
    const { forms, warns } = settings();
    forms[0].fields[0].value = 'edited';
    forms[1].fields[0].value = 'new name';
    forms[0].submit({});
    assert.equal(warns(), true);
    forms[1].fields[0].value = 'b';
    assert.equal(warns(), true, 'cancelling the navigation leaves the first edit unsaved');
});
