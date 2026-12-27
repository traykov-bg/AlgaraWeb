const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');

const source = fs.readFileSync(path.resolve(__dirname, '../../Algara.Web/wwwroot/js/admin-document-access.js'), 'utf8');
function screen() {
    const issue = {value: 'Sales.Issue', defaultChecked: true, checked: true};
    const cancel = {value: 'Sales.Cancel', defaultChecked: false, checked: false};
    const extra = {dataset: {extraRole: 'Sales.View Sales.Cancel Prices.Cost'}, checked: false};
    const values = ['Sales.Issue', 'Sales.Cancel', 'Prices.Cost', 'Sales.Cancel Sales.Issue'];
    const operation = { value: values[3], options: values.map(value => ({value, textContent: value})) };
    const status = {dataset: {}}, cost = {dataset: {check: 'Prices.Cost'}};
    const preview = {
        hidden: true, querySelector: s => s.endsWith('operation]') ? operation : status,
        querySelectorAll: s => s === '[data-check]' ? [cost] : extra.checked ? [extra] : []
    };
    const events = {}, prompts = [];
    const form = {addEventListener: (k, fn) => events[k] = fn};
    const editor = {
        querySelector: s => s === '[data-access-preview]' ? preview : form,
        querySelectorAll: s => [issue, cancel].filter(input => !s.includes(':checked') || input.checked),
        addEventListener: form.addEventListener
    };
    vm.runInNewContext(source, {
        document: {querySelector: () => editor},
        window: {confirm: text => { prompts.push(text); return false; }}
    });
    return {issue, cancel, extra, status, cost, events, prompts, preview, operation};
}
test('An additional role affects the simulation only and revoking it updates amounts and actions', () => {
    const x = screen();
    assert.equal(x.preview.hidden, false);
    assert.equal(x.status.dataset.allowed, 'false');
    assert.match(x.status.textContent, /Sales.Cancel/);
    x.extra.checked = true;
    x.events.change();
    assert.equal(x.status.dataset.allowed, 'true');
    assert.equal(x.cost.dataset.allowed, 'true');
    assert.equal(x.cancel.checked, false);
    x.events.submit({preventDefault: assert.fail});
    assert.equal(x.prompts.length, 0);
    x.extra.checked = false;
    x.events.change();
    assert.equal(x.status.dataset.allowed, 'false');
    assert.equal(x.cost.dataset.allowed, 'false');
});
test('Submissions can be cancelled and show both granted and removed rights', () => {
    const x = screen();
    x.issue.checked = false;
    x.cancel.checked = true;
    x.events.change();
    assert.equal(x.status.dataset.allowed, 'false');
    assert.match(x.status.textContent, /Sales.Issue/);
    let stopped = false;
    x.events.submit({preventDefault: () => stopped = true});
    assert.equal(stopped, true);
    assert.match(x.prompts[0], /− Sales.Issue/);
    assert.match(x.prompts[0], /\+ Sales.Cancel/);
});
test('Defaults recalculate the current action and direct sales require Orders.Create', () => {
    const x = screen();
    x.cancel.checked = true;
    x.events.click();
    assert.equal(x.status.dataset.allowed, 'true');
    x.operation.value = 'Sales.Handover Orders.Create';
    x.events.change();
    assert.match(x.status.textContent, /Служебно създаване на поръчки/);
});
