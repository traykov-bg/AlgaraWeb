const test = require('node:test');
const assert = require('node:assert/strict');
const { readFileSync } = require('node:fs');
const { runInNewContext } = require('node:vm');
const script = require.resolve('../../Algara.Web/wwwroot/js/admin-sales.js');
const { cents, lineAmount, returnAmount, limits, paymentTerms } = require(script);

test('direct sale uses exactly two decimal places and accepts either separator', () => {
    assert.equal(cents(' 1,5 '), 150);
    assert.equal(cents('700.01'), 70001);
    assert.equal(cents(0), 0);
    for (const bad of ['', '.02', '1e2', '1,200.20', '0.009', '-1', null])
        assert.equal(cents(bad), null);
});

test('the retail discount is rounded per unit before extending the quantity', () => {
    assert.deepEqual(lineAmount('190', '10', 2), { each: 17100, total: 34200 });
    assert.deepEqual(lineAmount('8.05', '50', 2), { each: 403, total: 806 });
    assert.deepEqual(lineAmount('0.01', '50', 3), { each: 1, total: 3 });
    assert.deepEqual(lineAmount('1199999.99', '0', 9999), { each: 119999999, total: 1199879990001 });
    assert.deepEqual(lineAmount(0, 0, 1), { each: 0, total: 0 });
    assert.deepEqual(lineAmount(1, 100, 1), { each: 0, total: 0 });
});

test('a malformed or out of range line does not contribute a misleading amount', () => {
    for (const [price, discount, qty] of [['', '5', 1], [1, '100.01', 1], [0, -1, 1], [1, 0, 0], [1, 0, 2.5],
        [1, 0, 10000], [1200000, 0, 1]]) assert.equal(lineAmount(price, discount, qty), null);
});

test('credit is proportional to the remainder and a final return consumes all residual cents', () => {
    assert.equal(returnAmount(44800, 2, 1), 22400);
    assert.equal(returnAmount(101, 2, 1), 51);
    assert.equal(returnAmount(50, 1, 1), 50);
    assert.equal(returnAmount(0, 2, 2), 0);
    for (const qty of [NaN, 0, -1, 0.1, 3]) assert.equal(returnAmount(100, 2, qty), null);
});

test('stock limits apply to goods, services always use one unit', () => {
    assert.equal(limits({ available: 2 }), 2);
    assert.equal(limits({ available: -1 }), 0);
    assert.equal(limits({ available: 10000 }), 9999);
    assert.equal(limits({ available: 0, isService: true }), 1);
});

test('payment controls exclude stale values when switching method or postponing payment', () => {
    assert.deepEqual(paymentTerms('full', 106000, '600'), { method: true, partial: false, due: false, balance: 0 });
    assert.deepEqual(paymentTerms('partial', 106000, '600'), { method: true, partial: true, due: true, balance: 46000 });
    assert.deepEqual(paymentTerms('none', 106000, '600'), { method: false, partial: false, due: true, balance: 106000 });
    assert.equal(paymentTerms('partial', 106000, '1100').balance, null);
    assert.equal(paymentTerms('partial', 106000, '').balance, null);
});

function field(value = '') {
    const label = {};
    return { value, label, closest() { return label; }, get valueAsNumber() { return Number(this.value); },
        addEventListener(event, callback) { this[event] = callback; } };
}
function open(fields, hidden = false) {
    const elements = {
        '[data-sale-review]': {}, '[data-credit-effect]': {}, '[data-credit-total]': {},
        '[data-sale-edit]': field(), '[data-sale-preview]': { remove() { this.removed = true; } }
    };
    const querySelector = key => elements[key];
    elements['[data-sale-editor]'] = { elements: { namedItem: k => fields[k] }, hidden, querySelector };
    runInNewContext(readFileSync(script, 'utf8'), { document: { querySelector, querySelectorAll: () => [], getElementById: () => ({ focus() {} }) } });
    return elements;
}

test('paired drafts switch independently and printing both does not change the default print selection', () => {
    const buttons = ['receipt', 'note'].map(paper => ({
        ...field(), dataset: { paper }, setAttribute(key, value) { this[key] = value; }
    }));
    const papers = { receipt: {}, note: { hidden: true } };
    const classes = new Set(), print = field(), both = field(), printed = [];
    const document = {
        querySelector: key => ({ '[data-print-sale]': print, '[data-print-both]': both })[key],
        querySelectorAll: key => key === '[data-paper]' ? buttons : [],
        getElementById: id => papers[id],
        body: { classList: { add: s => classes.add(s), remove: s => classes.delete(s) } }
    };
    runInNewContext(readFileSync(script, 'utf8'), { document, window: { print: () => printed.push(classes.has('print-pair')) } });
    buttons[1].click();
    assert.equal(buttons[1]['aria-pressed'], 'true');
    assert.equal(papers.note.hidden, false);
    assert.equal(papers.receipt.hidden, true);
    both.click();
    print.click();
    assert.deepEqual(printed, [true, false]);
    buttons[0].click();
    assert.equal(papers.note.hidden, true);
    assert.equal(papers.receipt.hidden, false);
});

test('a joint issue is opt-in and unavailable for a free return or an uninvoiced sale', () => {
    const row = field(), mode = field('false'), pair = field();
    mode.options = [{}, {}];
    pair.dataset = { invoiced: 'false' };
    row.selectedOptions = [{ dataset: { count: '1', total: '12.00', service: 'false' } }];
    const ui = open({ SourceDocumentItemN: row, ValueOnly: mode, Quantity: field('1'), CreditAmount: field(), IssueCreditNote: pair });
    assert.equal(pair.disabled, true);
    pair.dataset.invoiced = 'true';
    row.change();
    assert.equal(pair.disabled, false);
    assert.equal(pair.checked, false);
    pair.checked = true;
    pair.change();
    assert.match(ui['[data-sale-review]'].textContent, /двата документа/);
    row.selectedOptions[0].dataset.total = '0.00';
    row.change();
    assert.equal(pair.disabled, true);
    assert.equal(pair.checked, false);
});

test('starting from an invoice keeps both documents and respects both the line and invoice limits', () => {
    const row = field(), mode = field('false'), quantity = field('2'), amount = field();
    mode.options = [{}, {}];
    const pair = { ...field('true'), type: 'hidden', dataset: { limit: '60.00' } };
    row.selectedOptions = [{ dataset: { count: '2', total: '120.00', service: 'false' } }];
    const ui = open({ SourceDocumentItemN: row, ValueOnly: mode, Quantity: quantity, CreditAmount: amount,
        IssueCreditNote: pair, SourceInvoiceN: field('7') });
    const review = ui['[data-sale-review]'];
    assert.equal(review.disabled, true);
    assert.match(ui['[data-credit-effect]'].textContent, /60,00/);
    quantity.value = '1';
    quantity.input();
    assert.equal(review.disabled, false);
    mode.value = 'true';
    mode.change();
    assert.equal(amount.max, 60);
    amount.value = '60.01';
    amount.input();
    assert.equal(review.disabled, true);
    row.selectedOptions = [{ dataset: { count: '1', total: '12.30', service: 'true' } }];
    row.change();
    assert.equal(amount.max, 12.30);
    assert.equal(review.disabled, true);
    amount.value = '12.30';
    amount.input();
    assert.equal(review.disabled, false);
    assert.equal(pair.value, 'true');
    assert.ok(!pair.disabled);
});

test('switching credit lines excludes hidden values and prevents returning a service', () => {
    const row = field(), mode = field('false'), quantity = field('2'), amount = field('5.51');
    mode.options = [{}, {}];
    const item = (service, total) => ({ dataset: { count: '2', total, service: String(service) } });
    row.selectedOptions = [item(false, '448.00')];
    const ui = open({ SourceDocumentItemN: row, ValueOnly: mode, Quantity: quantity, CreditAmount: amount });
    assert.equal(amount.disabled, true);
    assert.equal(quantity.max, 2);
    assert.match(ui['[data-credit-total]'].textContent, /448,00/);
    row.selectedOptions = [item(true, '15.10')];
    row.change();
    assert.equal(mode.value, 'true');
    assert.equal(mode.options[0].disabled, true);
    assert.equal(quantity.disabled, true);
    assert.equal(amount.disabled, false);
    assert.equal(amount.value, '');
    assert.equal(amount.max, 15.1);
    row.selectedOptions = [item(false, '0.00')];
    row.change();
    assert.equal(mode.value, 'false');
    assert.equal(mode.options[1].disabled, true);
    assert.equal(quantity.disabled, false);
    assert.equal(amount.disabled, true);
    row.selectedOptions = [];
    row.change();
    assert.equal(ui['[data-sale-review]'].disabled, true);
});

test('a later receipt retains its status without offering a waybill or a new handover', () => {
    const status = field('Shipped');
    const ui = open({ Status: status }, true);
    ui['[data-sale-edit]'].click();
    assert.equal(ui['[data-sale-editor]'].hidden, false);
    assert.equal(status.value, 'Shipped');
    assert.equal(status.change, undefined);
});

test('editing a preview removes the issue form and keeps a waybill only for shipments', () => {
    const status = field('Shipped'), waybill = field('WB123');
    const ui = open({ Status: status, Waybill: waybill }, true);
    ui['[data-sale-edit]'].click();
    assert.equal(ui['[data-sale-editor]'].hidden, false);
    assert.equal(ui['[data-sale-preview]'].removed, true);
    assert.equal(waybill.disabled, false);
    status.value = 'Delivered';
    status.change();
    assert.equal(waybill.disabled, true);
    status.value = 'Shipped';
    status.change();
    assert.equal(waybill.value, 'WB123');
});

function cashier(draft, expected = '2', suggestion = true) {
    const node = (value = '') => Object.assign(field(value), {
        dataset: {}, children: [], append(...children) { this.children.push(...children); },
        replaceChildren() { this.children = []; }, setAttribute(key, value) { this[key] = value; },
        stepUp() { this.value = String(this.valueAsNumber + 1); }, focus() {},
        setCustomValidity(message) { this.message = message; }
    });
    const controls = { StoreN: node('1'), Payment: node('full'), Amount: node(), MethodN: node('2'),
        PayType: node(expected), DueOn: node(), PartnerN: node() };
    if (suggestion) controls.PayType.dataset.followMethod = 'true';
    const elements = { '#sale-buyer-hint': node() };
    for (const name of ['lines', 'catalog', 'search', 'review', 'total', 'empty', 'remainder', 'buyer', 'customers', 'retail'])
        elements['[data-sale-' + name + ']'] = node();
    const get = name => elements['[data-sale-' + name + ']'];
    controls.IssueInvoice = node();
    controls.InvoiceMethodN = Object.assign(node(), { options: [{}] });
    controls.PayType.selectedOptions = [{ textContent: 'Карта' }];
    for (const name of ['pair-label','pair-hint','buyer-label','report-hint','retail-option','options','current'])
        elements['[data-sale-' + name + ']'] = node();
    get('buyer').label.addEventListener = () => {};
    get('options').hidden = true;
    get('catalog').dataset.url = '/products';
    get('customers').dataset.url = '/customers';
    get('lines').dataset.draft = JSON.stringify(draft);
    const querySelector = key => elements[key];
    elements['[data-sale-editor]'] = { elements: { namedItem: k => controls[k] }, querySelector };
    const cloneNode = () => {
        const row = { remove() { this.removed = true; } };
        const refs = {};
        for (const name of ['remove', 'name', 'code', 'subtotal', 'unit']) refs['[data-' + name + ']'] = row[name + 'El'] = node();
        const fields = ['ProductN', 'VariantN', 'UnitPrice', 'Quantity', 'Discount'].map(name => {
            const input = refs['[data-field="' + name + '"]'] = row[name] = node();
            input.dataset.field = name;
            return input;
        });
        row.querySelector = k => refs[k];
        row.querySelectorAll = () => fields;
        return { firstElementChild: row };
    };
    let timer, result;
    runInNewContext(readFileSync(script, 'utf8'), {
        document: { querySelector, querySelectorAll: () => [], addEventListener() {},
            getElementById: () => ({ content: { cloneNode } }), createElement: () => node() },
        setTimeout(callback) { timer = callback; }, clearTimeout() { timer = null; }, URL, URLSearchParams,
        location: { href: 'https://example.test/' }, fetch: async () => ({ ok: true, json: () => result })
    });
    return { get, controls, respond(data) { result = data; return timer(); } };
}

test('direct sale restores discounted rows, merges only matching variants and reindexes after removal', async () => {
    const a = { productN: 12, variantN: 3, name: 'Рио', price: 200, available: 2 };
    const b = { ...a, variantN: 5 };
    const ui = cashier({ products: [a], lines: [{ productN: 12, variantN: 3, quantity: 1, unitPrice: 190, discount: 10 }] });
    assert.match(ui.get('total').textContent, /171,00/);
    await ui.respond([a, b]);
    const [oak, pine] = ui.get('catalog').children;
    oak.click();
    assert.match(ui.get('total').textContent, /342,00/);
    assert.equal(oak.disabled, true);
    pine.click();
    const [first, second] = ui.get('lines').children;
    assert.equal(first.Discount.value, 10);
    assert.equal(second.Quantity.name, 'Lines[1].Quantity');
    first.removeEl.click();
    assert.equal(second.VariantN.value, 5);
    assert.equal(second.Quantity.name, 'Lines[0].Quantity');
    assert.equal(oak.disabled, false);
    assert.match(ui.get('total').textContent, /200,00/);
    second.removeEl.click();
    assert.equal(ui.get('review').disabled, true);
});

test('postponement needs a chosen customer and changing search discards the old ID', async () => {
    const ui = cashier({ products: [], lines: [] });
    const { Payment, DueOn, MethodN, Amount, PartnerN } = ui.controls;
    const buyer = ui.get('buyer');
    assert.equal(DueOn.disabled, true);
    Payment.value = 'none';
    Payment.change();
    assert.equal(buyer.required, true);
    assert.equal(MethodN.disabled, true);
    assert.equal(Amount.disabled, true);
    assert.equal(DueOn.disabled, false);
    buyer.value = 'Кли';
    buyer.input();
    assert.ok(buyer.message);
    await ui.respond([{ n: 42, name: 'Клиент 42' }]);
    ui.get('customers').children[0].click();
    assert.equal(PartnerN.value, 42);
    assert.equal(buyer.message, '');
    buyer.value = 'друг';
    buyer.input();
    assert.equal(PartnerN.value, '');
    assert.ok(buyer.message);
    Payment.value = 'full';
    Payment.change();
    ui.get('retail').click();
    assert.equal(buyer.required, false);
    assert.equal(buyer.value, '');
    assert.equal(buyer.message, '');
    assert.equal(DueOn.disabled, true);
});

test('a fresh expected method follows payment changes until an explicit selection', () => {
    const { Payment, MethodN, PayType } = cashier({ products: [], lines: [] }).controls;
    MethodN.value = '5';
    MethodN.change();
    assert.equal(PayType.value, '5');
    Payment.value = 'partial';
    Payment.change();
    MethodN.value = '7';
    MethodN.change();
    assert.equal(PayType.value, '7');
    PayType.value = '3';
    PayType.change();
    assert.equal(MethodN.value, '7');
    MethodN.value = '2';
    MethodN.change();
    Payment.value = 'none';
    Payment.change();
    assert.equal(PayType.value, '3');
    assert.ok(!PayType.disabled && !PayType.label.hidden);
    assert.equal(MethodN.disabled, true);
});

test('postponement clears only an implicit suggestion and preserves a chosen future method', () => {
    const { Payment, MethodN, PayType } = cashier({ products: [], lines: [] }).controls;
    Payment.value = 'none';
    Payment.change();
    assert.equal(PayType.value, '');
    assert.ok(!PayType.disabled && !PayType.label.hidden);
    PayType.value = '5';
    PayType.change();
    Payment.value = 'full';
    Payment.change();
    assert.equal(PayType.value, '5');
    assert.equal(MethodN.value, '2');
    assert.equal(MethodN.disabled, false);
});

test('a restored draft does not replace an expected or missing method with a real payment method', () => {
    for (const previous of ['2', '6', '']) {
        const { MethodN, PayType } = cashier({ products: [], lines: [] }, previous, false).controls;
        MethodN.value = '4';
        MethodN.change();
        assert.equal(PayType.value, previous);
    }
});

test('only a fully settled direct sale permits a retail report, a named buyer switches the second paper', async () => {
    const ui = cashier({ products: [], lines: [] });
    const { Payment, IssueInvoice, InvoiceMethodN, PartnerN } = ui.controls;
    const title = () => ui.get('pair-label').textContent;
    assert.equal(title(), 'Издай и „Отчет продажба“');
    assert.equal(ui.get('review').textContent, 'Преглед на разписката');
    assert.equal(ui.get('report-hint').hidden, true);
    IssueInvoice.checked = true;
    IssueInvoice.change();
    assert.equal(ui.get('review').textContent, 'Преглед на двата документа');
    assert.equal(ui.get('report-hint').hidden, false);
    assert.equal(InvoiceMethodN.disabled, true);
    for (const mode of ['partial','none']) {
        Payment.value = mode;
        Payment.change();
        assert.equal(title(), 'Издай и фактура');
        assert.equal(ui.get('report-hint').hidden, true);
        assert.equal(ui.get('buyer').required, true);
        assert.equal(ui.get('retail').hidden, true);
        assert.equal(ui.get('retail-option').hidden,true);
        assert.equal(ui.get('current').hidden,true);
        ui.get('buyer').focus();
        assert.equal(ui.get('options').hidden,true);
        assert.equal(InvoiceMethodN.disabled, false);
    }
    ui.get('buyer').value = 'Фирма';
    ui.get('buyer').input();
    await ui.respond([{ n: 9, name:'Фирма ООД' }]);
    ui.get('customers').children[0].click();
    Payment.value = 'full';
    Payment.change();
    assert.equal(PartnerN.value, 9);
    assert.equal(title(), 'Издай и фактура');
    assert.equal(InvoiceMethodN.disabled, false);
    assert.match(InvoiceMethodN.options[0].textContent, /Карта/);
    ui.get('retail').click();
    assert.equal(PartnerN.value, '');
    assert.equal(title(), 'Издай и „Отчет продажба“');
    assert.equal(InvoiceMethodN.disabled, true);
});

function orderForm({ partner = '', paired = true, preview = false, checks = 0, fixed = false } = {}) {
    const node = value => Object.assign(field(value), {
        dataset: {}, focus() {}, setCustomValidity(message) { this.message = message; }
    });
    const controls = {
        Status: node('Delivered'), Waybill: node(), PayType: Object.assign(node('1'), { selectedOptions:[{ textContent:'Банков превод' }] }),
        InvoiceMethodN: Object.assign(node('2'), { options:[{}] }), IssueInvoice:Object.assign(node(), { checked:paired })
    };
    if (!fixed) controls.PartnerN = node(partner);
    function container(id) {
        const refs = {};
        const keys = ['review','pair-label','pair-hint','report-hint','advice'];
        if (!fixed) keys.push('buyer','buyer-label','customers','retail','requested','new','retail-option','options','current');
        for (const k of keys) refs['[data-sale-' + k + ']'] = node();
        const get = name => refs['[data-sale-' + name + ']'];
        refs['#' + id + '-buyer-hint'] = node();
        if (!fixed) {
            get('requested').dataset = { n:'25',name:'Комфорт Про ООД' };
            get('buyer').value = partner ? 'Комфорт Про ООД' : '';
            get('buyer').label.addEventListener = () => {};
            get('options').hidden = true;
            get('retail-option').hidden = false;
        }
        return { get, querySelector: key => refs[key], remove() { this.removed = true; } };
    }
    const editor = Object.assign(container('sale'), {
        hidden:preview, elements:{ namedItem:name => controls[name] }, reviews:0, requestSubmit() { this.reviews++; }
    });
    const draft = container('sale-preview');
    const confirmed = node(), issue = node(), edit = node();
    const prerequisites = Array.from({length:checks}, () => node());
    const document = {
        querySelector: key => ({
            '[data-sale-editor]':editor, '[data-sale-preview]':draft, '[data-sale-confirm]':confirmed,
            '[data-sale-edit]':edit, '[data-sale-issue]':issue
        })[key],
        querySelectorAll: key => key === '[data-sale-prerequisite]' ? prerequisites : [],
        addEventListener() {},
        getElementById: () => node()
    };
    runInNewContext(readFileSync(script, 'utf8'), { document, clearTimeout() {}, setTimeout() {} });
    return { controls, editor, draft, prerequisites, confirmed, issue, edit };
}

test('an invoice request is a hint, a firm is chosen only explicitly, and disabling the pair keeps it', () => {
    const { controls, editor } = orderForm();
    const get = editor.get;
    assert.equal(get('pair-label').textContent, 'Издай и „Отчет продажба“');
    assert.equal(get('buyer').required, false);
    assert.equal(controls.PartnerN.value, '');
    assert.match(get('advice').textContent,/изберете фирма/);
    assert.equal(get('requested').hidden,false);
    get('requested').click();
    assert.equal(controls.PartnerN.value, '25');
    assert.equal(get('buyer').value, 'Комфорт Про ООД');
    assert.equal(get('pair-label').textContent, 'Издай и фактура');
    assert.equal(get('requested').hidden,true);
    assert.match(get('advice').textContent,/съвпада/);
    assert.equal(controls.InvoiceMethodN.disabled, false);
    controls.IssueInvoice.checked = false;
    controls.IssueInvoice.change();
    assert.equal(controls.InvoiceMethodN.disabled, true);
    assert.equal(controls.PartnerN.value,'25');
    assert.equal(controls.InvoiceMethodN.value,'2');
    assert.equal(get('buyer-label').textContent,'Получател на разписката');
    assert.match(get('advice').textContent,/само стоковата разписка/);
    controls.IssueInvoice.checked = true;
    controls.IssueInvoice.change();
    assert.equal(controls.InvoiceMethodN.disabled, false);
    assert.equal(get('buyer-label').textContent,'Получател на двата документа');
    get('retail').click();
    assert.equal(controls.PartnerN.value, '');
    assert.equal(get('pair-label').textContent, 'Издай и „Отчет продажба“');
    assert.equal(controls.InvoiceMethodN.disabled, true);
});

test('a firm order without a recipient picker uses the normal invoice even on an initially unchecked sale', () => {
    const { controls, editor } = orderForm({ fixed:true, paired:false });
    assert.equal(editor.get('pair-label').textContent,'Издай и фактура');
    assert.equal(controls.InvoiceMethodN.disabled,true);
    controls.IssueInvoice.checked = true;
    controls.IssueInvoice.change();
    assert.equal(controls.InvoiceMethodN.disabled,false);
    assert.equal(editor.get('report-hint').hidden,true);
    controls.PayType.selectedOptions[0].textContent = 'Карта';
    controls.PayType.change();
    assert.equal(controls.InvoiceMethodN.options[0].textContent,'От разписката · Карта');
});

test('the retail buyer remains selectable above search results, including during an unfinished lookup', () => {
    const { editor,controls } = orderForm();
    const get = editor.get;
    assert.equal(get('current').hidden,false);
    get('requested').click();
    assert.equal(get('current').hidden,true);
    get('buyer').focus();
    assert.equal(get('options').hidden,false);
    assert.equal(get('retail-option').hidden,false);
    get('buyer').value = 'Фирм';
    get('buyer').input();
    assert.equal(get('options').hidden,false);
    assert.equal(get('retail-option').hidden,false);
    assert.ok(get('buyer').message);
    get('retail-option').click();
    assert.equal(get('buyer').message,'');
    assert.equal(controls.PartnerN.value,'');
    assert.equal(get('options').hidden,true);
    assert.equal(get('current').hidden,false);
    assert.equal(get('pair-label').textContent,'Издай и „Отчет продажба“');
    get('buyer').click();
    get('buyer').keydown({ key:'Escape' });
    assert.equal(get('options').hidden,true);
});

test('the preview retail search option triggers a fresh report and drops the invoice override', () => {
    const { draft,editor,confirmed,controls } = orderForm({ partner:'25',preview:true });
    confirmed.checked = true;
    confirmed.change();
    draft.get('buyer').focus();
    assert.equal(draft.get('options').hidden,false);
    draft.get('buyer').value = 'друг';
    draft.get('buyer').input();
    assert.equal(confirmed.disabled,true);
    draft.get('retail-option').click();
    assert.equal(controls.PartnerN.value,'');
    assert.equal(controls.InvoiceMethodN.disabled,true);
    assert.equal(editor.get('current').hidden,false);
    assert.equal(editor.reviews,1);
});

test('selecting a new recipient from the dialog updates the editor without auto-submission', () => {
    const { controls, editor } = orderForm();
    editor.get('new')['sale-recipient-created']({ detail:{ n:17, name:'Нова фирма' } });
    assert.equal(controls.PartnerN.value,17);
    assert.equal(editor.get('buyer').value,'Нова фирма');
    assert.match(editor.get('advice').textContent,/различен/);
    assert.equal(editor.reviews,0);
    assert.equal(editor.get('pair-label').textContent,'Издай и фактура');
});

test('advance and zero approvals must precede final confirmation and changes revoke it', () => {
    for (const checks of [1,2]) {
        const { confirmed,issue,prerequisites } = orderForm({ preview:true, fixed:true, checks });
        assert.equal(confirmed.disabled,true);
        assert.equal(issue.disabled,true);
        for (const input of prerequisites) {
            assert.equal(confirmed.disabled,true);
            input.checked = true;
            input.change();
        }
        assert.equal(confirmed.disabled,false);
        assert.equal(issue.disabled,true);
        confirmed.checked = true;
        confirmed.change();
        assert.equal(issue.disabled,false);
        prerequisites[0].checked = false;
        prerequisites[0].change();
        assert.equal(confirmed.checked,false);
        assert.equal(confirmed.disabled,true);
        assert.equal(issue.disabled,true);
        prerequisites[0].checked = true;
        prerequisites[0].change();
        assert.equal(confirmed.disabled,false);
        assert.equal(issue.disabled,true);
    }
});

test('a buyer change in preview discards the old ticket and submits a fresh preview only', () => {
    for (const action of ['requested','retail','new']) {
        const { draft,editor,confirmed,issue,controls } = orderForm({ preview:true, partner:action==='retail'?'25':'' });
        assert.equal(confirmed.disabled,false);
        confirmed.checked = true;
        confirmed.change();
        assert.equal(issue.disabled,false);
        draft.get('buyer').value = 'Кли';
        draft.get('buyer').input();
        assert.equal(issue.disabled,true);
        assert.equal(confirmed.checked,false);
        assert.equal(confirmed.disabled,true);
        assert.equal(editor.reviews,0);
        if (action==='new') draft.get('new')['sale-recipient-created']({ detail:{ n:17, name:'Нова фирма' } });
        else draft.get(action).click();
        assert.equal(editor.reviews,1);
        assert.equal(draft.removed,true);
        assert.equal(controls.PartnerN.value,action==='new'?17:action==='retail'?'':'25');
        assert.equal(controls.InvoiceMethodN.disabled,action==='retail');
        assert.equal(controls.IssueInvoice.checked,true);
    }
});
