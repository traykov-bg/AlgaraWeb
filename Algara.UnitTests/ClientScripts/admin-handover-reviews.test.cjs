const test = require('node:test');
const assert = require('node:assert/strict');
const { readFileSync } = require('node:fs');
const { runInNewContext } = require('node:vm');
const script = readFileSync(require.resolve('../../Algara.Web/wwwroot/js/admin-handover-reviews.js'), 'utf8');

function element(props = {}) {
    const listeners = {};
    return {
        ...props,
        addEventListener(name, fn) { (listeners[name] ??= []).push(fn); },
        setAttribute(name, value) { this[name] = value; },
        fire(name, event = {}) {
            let prevented = false;
            for (const listener of listeners[name] ?? [])
                listener({ ...event, preventDefault() { prevented = true; } });
            return !prevented;
        }
    };
}

function fixture(actions, previous = '', dateForm = null) {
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
        getElementById: id => id === 'hr-dialog' ? dialog : id === 'hr-date-form' ? dateForm : null,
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

function delivery(proposed = '2026-11-07') {
    const event = proposed ? element({ checked: true, dataset: { day: proposed } }) : null;
    const other = element({ checked: !proposed });
    const date = element({
        min: '2026-11-07', max: '2026-12-28', value: '', validity: { valid: true },
        focus() { this.focused = true; }
    });
    const reason = element({ maxLength: 500, value: '' });
    const verified = element({ checked: false });
    const submit = {};
    const fields = {
        actual: date, 'date-reason': reason, verified, 'date-save': submit,
        'custom-date': {}, 'date-error': {}, 'date-reason-error': {}, 'date-preview': {}, 'confirm-day': {}
    };
    const form = element({
        querySelector(selector) {
            if (selector === 'input[value="Event"]') return event;
            if (selector === 'input[value="Other"]') return other;
            return fields[selector.slice('#hr-'.length)];
        }
    });
    const review = fixture(['Defer'], 'Проверка при куриера', form);
    function source(manual) {
        other.checked = manual;
        if (event) event.checked = !manual;
        (manual ? other : event).fire('change');
    }
    function change(input, text) { input.value = text; input.fire('input'); }
    function verify(checked = true) { verified.checked = checked; verified.fire('change'); }
    return { fields, date, reason, verified, submit, form, review, source, change, verify };
}

test('the delivery event suggests a day but requires independent confirmation and a reason', () => {
    const f = delivery('2026-11-15');
    assert.equal(f.fields['date-preview'].textContent, '15.11.2026');
    assert.equal(f.fields['confirm-day'].textContent, 'на 15.11.2026 г.');
    assert.equal(f.fields['custom-date'].hidden, true);
    assert.equal(f.date.disabled, true);
    assert.equal(f.date.required, false);
    assert.equal(f.reason.value, '');
    assert.equal(f.verified.checked, false);
    assert.equal(f.submit.disabled, true);
    for (const text of ['', ' \t\n\u00a0', 'а'.repeat(501)]) {
        f.change(f.reason, text);
        f.verify();
        assert.equal(f.reason['aria-invalid'], 'true');
        assert.equal(f.fields['date-reason-error'].hidden, false);
        assert.equal(f.submit.disabled, true);
        assert.equal(f.form.fire('submit'), false);
    }
    f.change(f.reason, 'а'.repeat(500));
    assert.equal(f.reason['aria-invalid'], 'false');
    assert.equal(f.verified.checked, false);
    assert.equal(f.form.fire('submit'), false);
    f.verify();
    assert.equal(f.submit.disabled, false);
    f.verify(false);
    assert.equal(f.form.fire('submit'), false);
    f.verify();
    assert.equal(f.form.fire('submit'), true);
    assert.equal(f.submit.disabled, true);
    assert.equal(f.form.fire('submit'), false);
    f.review.window.fire('pageshow', { persisted: true });
    assert.equal(f.verified.checked, false);
    assert.equal(f.form.fire('submit'), false);
    f.verify();
    assert.equal(f.form.fire('submit'), true);
});

for (const day of ['2026-11-07', '2026-11-30', '2026-12-28']) {
    test('manual delivery accepts ' + day + ' and preserves the date separately from the event', () => {
        const f = delivery();
        f.source(true);
        assert.equal(f.date.focused, true);
        assert.equal(f.date.disabled, false);
        assert.equal(f.date.required, true);
        assert.equal(f.date.value, '');
        assert.equal(f.verified.disabled, true);
        f.change(f.reason, 'По протокол');
        f.change(f.date, day);
        assert.equal(f.fields['date-preview'].textContent, day.split('-').reverse().join('.'));
        assert.equal(f.verified.disabled, false);
        assert.equal(f.form.fire('submit'), false);
        f.verify();
        assert.equal(f.form.fire('submit'), true);
        assert.equal(f.date.disabled, false);
        assert.equal(f.date.value, day);
        assert.equal(f.verified.checked, true);
    });
}

test('without a status event, the actual day must be valid and inside the server bounds', () => {
    const f = delivery(null);
    assert.equal(f.fields['custom-date'].hidden, false);
    assert.equal(f.date.required, true);
    assert.equal(f.fields['date-error'].hidden, true);
    f.date.fire('blur');
    assert.equal(f.fields['date-error'].hidden, false);
    assert.equal(f.date['aria-invalid'], 'true');
    f.change(f.reason, 'Подписан документ');
    for (const day of ['', '2026-11-06', '2026-11-31', '2026-12-29']) {
        f.date.validity.valid = day !== '2026-11-31';
        f.change(f.date, day);
        f.verify();
        assert.equal(f.fields['date-error'].hidden, false);
        assert.equal(f.verified.disabled, true);
        assert.equal(f.submit.disabled, true);
        assert.equal(f.form.fire('submit'), false);
    }
    f.change(f.date, '2026-12-01');
    assert.equal(f.date['aria-invalid'], 'false');
    assert.equal(f.fields['date-error'].hidden, true);
    f.verify();
    assert.equal(f.form.fire('submit'), true);
});

test('changing source, day or reason resets consent and rechecks even a silent form change', () => {
    const f = delivery();
    f.change(f.reason, 'Проверено');
    f.verify();
    f.source(true);
    assert.equal(f.verified.checked, false);
    f.change(f.date, '2026-11-07');
    f.verify();
    f.change(f.date, '2026-11-08');
    assert.equal(f.verified.checked, false);
    assert.equal(f.form.fire('submit'), false);
    f.verify();
    f.change(f.reason, 'Друг източник');
    assert.equal(f.verified.checked, false);
    f.verify();
    f.date.value = '2026-11-17';
    assert.equal(f.form.fire('submit'), false);
    f.verify();
    f.reason.value = 'Променено';
    assert.equal(f.form.fire('submit'), false);
    f.verify();
    f.source(false);
    assert.equal(f.date.value, '');
    assert.equal(f.date.disabled, true);
    assert.equal(f.verified.checked, false);
    assert.equal(f.fields['date-preview'].textContent, '07.11.2026');
    f.verify();
    f.source(true);
    assert.equal(f.date.value, '');
    assert.equal(f.verified.checked, false);
    assert.equal(f.form.fire('submit'), false);
});

test('defer remains separate and never copies a draft delivery reason or requires a date', () => {
    const f = delivery();
    f.source(true);
    f.change(f.reason, 'Чернова за датата');
    f.review.buttons.Defer.fire('click');
    assert.match(f.review.info.textContent, /датата на доставка ще остане празна/i);
    assert.equal(f.review.reason.value, 'Проверка при куриера');
    assert.equal(f.review.form.fire('submit'), true);
    assert.equal(f.submit.disabled, true);
    assert.equal(f.form.fire('submit'), false);
});
