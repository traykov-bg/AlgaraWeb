const test = require('node:test');
const assert = require('node:assert/strict');
const { readFileSync } = require('node:fs');
const { runInNewContext } = require('node:vm');
const source = readFileSync(require.resolve('../../Algara.Web/wwwroot/js/payments.js'), 'utf8');

function edit(currentStatus, allowWaybill = true, posted = currentStatus, waiting = false) {
    const status = { value: posted, addEventListener(event, listener) { this[event] = listener; } };
    const field = () => ({
        input: { value: '', dataset: { original: '' }, addEventListener(event, listener) { this[event] = listener; } },
        querySelector() { return this.input; }
    });
    const waybill = allowWaybill ? field() : null;
    const delivery = field();
    const reason = {}, label = {}, save = {}, plan = {};
    const notices = [{ dataset: { statusPaymentNotice: '1', reasonLabel: 'Капаро' } }];
    const fields = {
        '[name="status"]': status, '[data-delivery-date]': delivery, '[data-waybill]': waybill,
        '[data-payment-exception]': {}, '[name="paymentException"]': reason, '[data-payment-exception-label]': label,
        '[data-payment-error-status]': { dataset: {}, querySelector() { return null; } },
        '[data-status-save]': save, '[data-status-plan]': plan
    };
    const form = {
        dataset: { currentStatus, waiting: String(waiting) },
        querySelector(key) { return fields[key]; },
        querySelectorAll(key) { return key === '[data-status-payment-notice]' ? notices : []; }
    };
    const document = { querySelector: key => key === '[data-order-status-form]' ? form : null, querySelectorAll: () => [] };
    runInNewContext(source, { document });
    return { status, save, plan, waybill, delivery, reason, label, select(value) { status.value = value; status.change(); } };
}

test('individual work allows early tracking without enabling shipment or delivery', () => {
    const pending = edit('0', true, '1', true);
    assert.equal(pending.waybill.input.disabled, false);
    assert.equal(pending.save.disabled, false);
    const confirmed = edit('1', true, '1', true);
    confirmed.waybill.input.value = 'TRACK';
    confirmed.waybill.input.input();
    assert.equal(confirmed.save.disabled, false);
    confirmed.select('2');
    assert.equal(confirmed.save.disabled, true);
    confirmed.select('3');
    assert.equal(confirmed.save.disabled, true);
});

test('opening a pending order keeps the stored status until an explicit selection', () => {
    const ui = edit('0');
    assert.equal(ui.status.value, '0');
    assert.equal(ui.save.disabled, true);
    assert.equal(ui.plan.hidden, true);
    assert.equal(ui.waybill.input.disabled, true);
    ui.select('1');
    assert.equal(ui.save.disabled, false);
    assert.equal(ui.plan.hidden, false);
    assert.equal(ui.waybill.input.disabled, false);
    assert.equal(ui.reason.disabled, false);
    assert.equal(ui.label.textContent, 'Капаро');
    ui.waybill.input.value = 'WB123';
    ui.select('4');
    assert.equal(ui.plan.hidden, true);
    assert.equal(ui.waybill.input.disabled, true);
    assert.equal(ui.reason.disabled, true);
    ui.select('1');
    assert.equal(ui.waybill.input.value, 'WB123');
});

test('confirmed orders expose waybill updates independently from dispatch and delivery', () => {
    const ui = edit('1');
    assert.equal(ui.status.value, '1');
    assert.equal(ui.save.textContent, 'Запиши товарителницата');
    assert.equal(ui.save.disabled, true);
    ui.waybill.input.value = 'WB123';
    ui.waybill.input.input();
    assert.equal(ui.save.disabled, false);
    assert.equal(ui.waybill.hidden, false);
    assert.equal(ui.delivery.hidden, true);
    ui.select('2');
    assert.equal(ui.save.textContent, 'Отбележи изпращане');
    assert.equal(ui.waybill.hidden, false);
    ui.select('3');
    assert.equal(ui.delivery.hidden, false);
    assert.equal(ui.waybill.input.disabled, true);
    ui.select('1');
    assert.equal(ui.delivery.input.disabled, true);
    assert.equal(ui.waybill.input.disabled, false);
    ui.waybill.input.dataset.original = 'WB123';
    ui.waybill.input.value = ' WB123 ';
    ui.waybill.input.input();
    assert.equal(ui.save.disabled, true);
});

test('waiting for custom work hides the waybill-only action but allows confirmation', () => {
    const pending = edit('0', false, '1');
    assert.equal(pending.status.value, '1');
    assert.equal(pending.save.disabled, false);
    assert.equal(pending.plan.hidden, false);
    const confirmed = edit('1', false);
    assert.equal(confirmed.save.disabled, true);
    confirmed.select('4');
    assert.equal(confirmed.save.disabled, false);
});
