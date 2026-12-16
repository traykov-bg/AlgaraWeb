const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
const source = fs.readFileSync(path.join(__dirname, '../../Algara.Web/wwwroot/js/admin-order-editor.js'), 'utf8');
const amounts = require('../../Algara.Web/wwwroot/js/order-editing.js');

function editor() {
    const handlers = {}, events = {};
    const quantity = { value: '2', matches: () => false };
    const total = {}, line = {}, service = { value: '1,17' };
    const token = { value: 'reviewed' }, agreed = {
        checked: true, disabled: false, matches: () => true, classList: { remove() {} },
        setAttribute(name, value) { this[name] = value; }, removeAttribute(name) { delete this[name]; },
        focus() { this.focused = true; }
    };
    const feedback = { textContent: '', dataset: { agreementError: 'Confirm the order' }, scrollIntoView() { this.visible = true; } };
    const preview = { hidden: false }, stale = { hidden: true };
    const submit = { disabled: false, scrollIntoView() {} };
    const email = { value: 'buyer@example.test', dataset: { original: 'buyer@example.test' }, matches: () => false };
    const warning = {};
    const elements = {
        '[data-preview]': preview, '[data-submit]': submit, '[data-items-total]': total,
        '[type=checkbox][name=CustomerAgreed]': agreed, '[data-preview-stale]': stale,
        '[data-recipient-email]': email, '[data-guest-warning]': warning, '[data-agreement-error]': feedback
    };
    const lists = {
        '[data-staff-line]': [{ dataset: { price: '8.45' }, querySelector: key => key === '[data-quantity]' ? quantity : line }],
        '[data-offer-service], [data-agreed-service]': [
            { dataset: { agreedService: '2' } }, { dataset: {}, querySelector: () => service }
        ]
    };
    const form = {
        hasAttribute: key => key === 'data-staff-editor',
        querySelector: key => elements[key] ?? null,
        querySelectorAll: key => lists[key] ?? [],
        addEventListener: (key, fn) => { handlers[key] = fn; },
        elements: { namedItem: key => key === 'PreviewToken' ? token : null }
    };
    const document = {
        documentElement: { lang: 'en' },
        querySelectorAll: () => [],
        addEventListener: (key, fn) => { events[key] = fn; }
    };
    vm.runInNewContext(source, { document, Event, Option: class {}, window: { AlgaraOrderAmounts: amounts }, requestAnimationFrame: fn => fn() });
    function open(forms) {
        events['admin:editor']({ detail: { root: { querySelectorAll: key => key === 'form.oe-form' ? forms : [] } } });
    }
    return { open, form, handlers, quantity, total, line, service, token, agreed, preview, stale, submit, email, warning, lists, feedback };
}

test('the editor only activates for order forms and recalculates both service sources after a dialog refresh', () => {
    const { open, form, handlers, quantity, total, line, service } = editor();
    open([]);
    assert.deepEqual(handlers, {});
    open([form]);
    assert.equal(line.textContent, '€16.90');
    assert.equal(total.textContent, '€20.07');
    quantity.value = '3';
    handlers.input({ target: quantity });
    assert.equal(total.textContent, '€28.52');
    service.value = '1.001';
    handlers['order-services-changed']({ target: quantity });
    assert.equal(total.textContent, '—');
});

test('agreement preserves the signed preview but changing recipient email warns and blocks saving it', () => {
    const { open, form, handlers, agreed, token, stale, preview, submit, email, warning } = editor();
    open([form]);
    handlers.change({ target: agreed });
    assert.equal(token.value, 'reviewed');
    assert.equal(preview.hidden, false);
    assert.equal(warning.hidden, true);
    email.value = 'new@example.test';
    handlers.input({ target: email });
    assert.equal(token.value, '');
    assert.equal(agreed.checked, false);
    assert.equal(agreed.disabled, false);
    assert.equal(submit.disabled, true);
    assert.equal(preview.hidden, true);
    assert.equal(stale.hidden, false);
    assert.equal(warning.hidden, false);
});

test('only final save requires agreement and the operator can correct it without losing the quote', () => {
    const { open, form, handlers, agreed, token, preview, feedback } = editor();
    open([form]);
    let blocked = 0;
    const post = value => handlers.submit({ submitter: { value }, preventDefault() { blocked++; } });
    agreed.checked = false;
    post('preview');
    assert.equal(blocked, 0);
    assert.equal(feedback.textContent, '');
    post('submit');
    assert.equal(blocked, 1);
    assert.equal(feedback.textContent, 'Confirm the order');
    assert.equal(feedback.visible, true);
    assert.equal(agreed.focused, true);
    assert.equal(agreed['aria-invalid'], 'true');
    agreed.checked = true;
    handlers.input({ target: agreed });
    assert.equal(feedback.textContent, '');
    assert.equal(agreed['aria-invalid'], undefined);
    assert.equal(token.value, 'reviewed');
    assert.equal(preview.hidden, false);
    post('submit');
    assert.equal(blocked, 1);
});

test('stock checks group exact variants, respect custom builds and distinguish standard made-to-order goods', () => {
    const { open, form, handlers, lists } = editor();
    function productRow(variant, qty, available, backorder) {
        const label = { dataset: { available, backorder }, classList: { toggle(_, active) { label.shortage = active; } } };
        const comment = {};
        const elements = {
            '[name$=".ProductN"]': { value: '12' }, '[name$=".VariantN"]': { value: variant }, '[name$=".Quantity"]': { value: qty },
            '[data-field="Comment"]': comment, '[data-line-stock]': label
        };
        return { label, comment, checked: false, matches: () => false, closest: () => ({ querySelector: key => elements[key] }) };
    }
    const first = productRow('5', '2', '2', 'false'), second = productRow('5', '1', '2', 'false');
    const other = productRow('6', '1', '2', 'false'), custom = productRow('7', '2', '0', 'true');
    lists['[data-manufacture]'] = [first, second, other, custom];
    open([form]);
    assert.equal(first.label.shortage, true);
    assert.match(first.label.textContent, /2 .*3/);
    assert.match(first.label.textContent, /Обединете/);
    assert.equal(other.label.shortage, false);
    assert.equal(custom.label.shortage, false);
    assert.match(custom.label.textContent, /стандартния модел/);
    second.checked = true;
    handlers.change({ target: second });
    assert.equal(second.comment.required, true);
    assert.equal(first.label.shortage, false);
    assert.match(second.label.textContent, /без складова резервация/);
    second.checked = false;
    handlers.change({ target: second });
    assert.equal(second.comment.required, false);
    assert.equal(first.label.shortage, true);
});

test('switching from an invalid manual amount to a courier does not leave a locked invalid field', () => {
    const { open, form, lists } = editor();
    form.hasAttribute = key => key === 'data-order-editor';
    const amount = { value: '-', dispatchEvent(event) { this.updated = event.type; } };
    form.elements.namedItem = name => name === 'DeliveryAmount' ? amount : null;
    const handlers = [];
    const method = { value: '1', addEventListener(name, fn) { if (name === 'change') handlers.push(fn); } };
    const fields = {
        '[data-method]': method,
        '[data-city]': { querySelector: () => ({ addEventListener() {} }) },
        '[data-office]': { replaceChildren() {}, dataset: {} },
        '[data-staff-office]': {}, '[data-staff-address]': {}
    };
    lists['[data-destination]'] = [{ querySelector: key => fields[key] }];
    open([form]);
    assert.equal(amount.readOnly, false);
    assert.equal(amount.value, '-');
    method.value = '3';
    handlers.forEach(handle => handle({ type: 'change' }));
    assert.equal(amount.readOnly, true);
    assert.equal(amount.value, '0.00');
    assert.equal(amount.updated, 'input');
});
