const test = require('node:test');
const assert = require('node:assert/strict');
const { readFileSync } = require('node:fs');
const { runInNewContext } = require('node:vm');
const script = readFileSync(require.resolve('../../Algara.Web/wwwroot/js/admin-handover-reviews.js'), 'utf8');

function element(props = {}) {
    const listeners = {};
    return {
        ...props,
        addEventListener(name, fn) { listeners[name] = fn; },
        fire(name, event = {}) {
            let prevented = false;
            listeners[name]?.({ ...event, preventDefault() { prevented = true; } });
            return !prevented;
        }
    };
}

function fixture(actions, previous = '') {
    const window = element();
    const reason = element({ maxLength: 400, defaultValue: previous, focus() { this.focused = true; } });
    const fields = { reason, info: {}, title: {}, label: {}, decide: {}, action: {}, form: element() };
    const close = element();
    const dialog = actions.length ? element({
        open: false,
        showModal() { this.open = true; },
        close() { this.open = false; },
        querySelector(selector) { return fields[selector.slice('#hr-'.length)]; },
        querySelectorAll(selector) { return selector === '[data-hr-close]' ? [close] : []; }
    }) : null;
    const buttons = Object.fromEntries(actions.map(key => [key, element({ dataset: { reviewAction: key } })]));
    const active = { getBoundingClientRect: () => ({ top: 750 }), offsetHeight: 65 };
    const list = { querySelector: () => active, scrollTop: 0, clientHeight: 400, getBoundingClientRect: () => ({ top: 120 }) };
    const document = {
        querySelector: selector => selector === '.hr-rows' ? list : null,
        getElementById: id => id === 'hr-dialog' ? dialog : null,
        querySelectorAll: selector => selector === '[data-review-action]' ? Object.values(buttons) : []
    };
    runInNewContext(script, { document, window });
    function enter(text) { reason.value = text; reason.fire('input'); }
    return { ...fields, list, buttons, window, dialog, close, enter };
}

test('read-only pages can reveal the selected order without any decision controls', () => {
    const { dialog, list } = fixture([]);
    assert.equal(dialog, null);
    assert.ok(list.scrollTop > 0);
});

for (const [action, title] of [['Leave', 'Остави без разписка'], ['Defer', 'Остави за сверка'], ['Reopen', 'Нов преглед']]) {
    test(action + ' requires a nonblank reason within the limit and accepts a single submit', () => {
        const f = fixture([action]);
        assert.equal(f.form.fire('submit'), false);
        f.buttons[action].fire('click');
        assert.equal(f.dialog.open, true);
        assert.equal(f.title.textContent, title);
        assert.equal(f.action.value, action);
        assert.equal(f.reason.focused, true);
        assert.equal(f.decide.disabled, true);
        for (const invalid of ['', ' \t \n', 'а'.repeat(401)]) {
            f.enter(invalid);
            assert.equal(f.decide.disabled, true);
            assert.equal(f.form.fire('submit'), false);
        }
        f.enter('а'.repeat(400));
        assert.equal(f.decide.disabled, false);
        assert.equal(f.form.fire('submit'), true);
        assert.equal(f.decide.disabled, true);
        assert.equal(f.form.fire('submit'), false);
        f.window.fire('pageshow', { persisted: true });
        assert.equal(f.dialog.open, false);
        f.buttons[action].fire('click');
        assert.equal(f.decide.disabled, true);
    });
}

test('deferral reuses only its own previous note and cancellation does not carry a draft into leave', () => {
    const f = fixture(['Leave', 'Defer'], 'Сверка <данни>');
    f.buttons.Defer.fire('click');
    assert.equal(f.reason.value, 'Сверка <данни>');
    assert.equal(f.decide.disabled, false);
    f.enter('Незавършен текст');
    f.close.fire('click');
    assert.equal(f.form.fire('submit'), false);
    f.buttons.Leave.fire('click');
    assert.equal(f.reason.value, '');
    assert.equal(f.decide.disabled, true);
    f.close.fire('click');
    f.buttons.Defer.fire('click');
    assert.equal(f.reason.value, 'Сверка <данни>');
});
