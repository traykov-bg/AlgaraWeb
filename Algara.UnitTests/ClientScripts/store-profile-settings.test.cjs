const { test } = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const vm = require('node:vm');
const source = fs.readFileSync(require.resolve('../../Algara.Web/wwwroot/js/store-profile-settings.js'), 'utf8');

function node(children = {}, properties = {}) {
    const listeners = new Map();
    return {
        querySelector: key => children[key],
        querySelectorAll: key => children[key] || [],
        addEventListener(type, fn) { listeners.set(type, fn); },
        emit(type, event = {}) { listeners.get(type)?.(event); },
        ...properties
    };
}

function mount(children, ids = {}) {
    const window = node();
    const document = node({ '.prAccount': node(children) }, { getElementById: id => ids[id] });
    vm.runInNewContext(source, { window, document });
    return window;
}

function click(link, modifiers = {}) {
    const event = { button: 0, preventDefault() { this.defaultPrevented = true; }, ...modifiers };
    link.emit('click', event);
    return !!event.defaultPrevented;
}

test('password equality is validated on edits to either new password input', () => {
    const next = node({}, { value: 'sample-one' });
    const repeat = node({}, { value: 'sample-two', dataset: { mismatch: 'Different' },
        setCustomValidity(text) { this.error = text; } });
    mount({ '.prPassword': { elements: { 'Password.NewPassword': next, 'Password.ConfirmPassword': repeat } } });
    repeat.emit('input');
    assert.equal(repeat.error, 'Different');
    next.value = repeat.value;
    next.emit('input');
    assert.equal(repeat.error, '');
    repeat.value = '';
    repeat.emit('input');
    assert.equal(repeat.error, '');
});

test('deletion requires agreement and closing the dialog clears both confirmations', () => {
    const agreement = node({}, { checked: false });
    const submit = {};
    const password = { value: 'sample' };
    const dialog = node({
        '[name="DeleteAccount.ConfirmDeletion"][type="checkbox"]': agreement,
        '[type="submit"]': submit, '[type="password"]': password
    });
    const window = mount({ '#prDelete': dialog });
    assert.equal(submit.disabled, true);
    agreement.checked = true;
    agreement.emit('change');
    assert.equal(submit.disabled, false);
    dialog.emit('close');
    assert.equal(agreement.checked, false);
    assert.equal(submit.disabled, true);
    assert.equal(password.value, '');
    agreement.checked = true;
    window.emit('pageshow');
    assert.equal(submit.disabled, false);
});

function addresses(failedPost = false) {
    const input = (field, type = 'text') => ({
        name: 'Address.' + field, type, value: 'posted', classList: { remove() {} },
        removeAttribute() {}, focus() { this.focused = true; }
    });
    const fields = [input('N', 'hidden'), input('City'), input('ExpectedVersion', 'hidden'),
        input('ExpectedAccountVersion', 'hidden'), input('IsDefault', 'checkbox'), input('IsDefault', 'hidden')];
    const title = { dataset: { new: 'New', edit: 'Edit' } };
    const error = { textContent: 'Server error' };
    const cancel = node();
    const dialog = node({
        '#addressModalTitle': title, '[data-pr-close]': cancel,
        'input[name^="Address."]': fields, '.field-validation-error, .validation-summary-errors': [error],
        '.input-validation-error:not([type="hidden"])': fields[1]
    }, {
        open: failedPost,
        removeAttribute(name) { assert.equal(name, 'open'); this.open = false; },
        showModal() { assert.equal(this.open, false); this.open = true; },
        close() { this.open = false; }
    });
    const trigger = data => node({}, {
        getAttribute: () => 'addressModal',
        dataset: { address: JSON.stringify({ ExpectedVersion: 'book', ExpectedAccountVersion: 'profile', ...data }) }
    });
    const edit = trigger({ N: 12, City: '<sample>', IsDefault: true });
    const add = trigger({ N: null, City: '', IsDefault: false });
    mount({ '.prDialog': [dialog], '[data-pr-open]': [edit, add] }, { addressModal: dialog });
    return { fields, title, error, cancel, edit, add, dialog };
}

test('address editor uses the chosen row and resets values for a new address', () => {
    const { fields, title, cancel, edit, add, dialog } = addresses();
    assert.equal(click(edit), true);
    assert.equal(dialog.open, true);
    assert.equal(title.textContent, 'Edit');
    assert.deepEqual(fields.slice(0, 4).map(f => f.value), [12, '<sample>', 'book', 'profile']);
    assert.equal(fields[4].checked, true);
    assert.equal(fields[4].disabled, true);
    assert.equal(fields[5].disabled, false);
    assert.equal(click(cancel), true);
    assert.equal(dialog.open, false);
    click(add);
    assert.equal(title.textContent, 'New');
    assert.equal(fields[0].value, '');
    assert.equal(fields[1].value, '');
    assert.equal(fields[4].checked, false);
    assert.equal(fields[4].disabled, false);
    assert.equal(fields[5].disabled, true);
});

test('a rejected address POST reopens with its original versions, errors and unsaved content', () => {
    const { dialog, fields, error, cancel, edit } = addresses(true);
    assert.equal(dialog.open, true);
    assert.equal(fields[1].focused, true);
    assert.equal(error.textContent, 'Server error');
    assert.ok(fields.every(f => f.value === 'posted'));
    click(cancel);
    click(edit);
    assert.equal(error.textContent, '');
    assert.equal(fields[2].value, 'book');
});

test('modified clicks and browsers without modal support keep the fallback links', () => {
    const { edit, dialog } = addresses();
    assert.equal(click(edit, { ctrlKey: true }), false);
    assert.equal(dialog.open, false);
    const plain = node({}, { getAttribute: () => 'fallback' });
    mount({ '.prDialog': [{}], '[data-pr-open]': [plain] }, { fallback: {} });
    assert.equal(click(plain), false);
});
