const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const vm = require('node:vm');
const source = fs.readFileSync(require('node:path').join(__dirname, '../../Algara.Web/wwwroot/js/checkout.js'), 'utf8');

function fixture({ guest = true, hash = '', site = false, fallback = false,
    restricted = false, pos = false, bank = true, method = '0', payment = 'OnReceipt' } = {}) {
    const nodes = {}, fields = {}, timers = new Set(), calls = [];
    function node() {
        return {
            value: '', checked: false, hidden: false, disabled: false, textContent: '', dataset: {},
            handlers: {}, children: [], attributes: {},
            addEventListener(event, fn) { (this.handlers[event] ??= []).push(fn); },
            fire(event, props) {
                const e = { target: this, prevented: false, preventDefault() { this.prevented = true; }, ...props };
                for (const fn of this.handlers[event] ?? []) fn(e);
                return e;
            },
            setAttribute(key, value) { this.attributes[key] = value; },
            removeAttribute(key) { delete this.attributes[key]; },
            setCustomValidity(message) { this.error = message; },
            replaceChildren(...children) { this.children = children; },
            append(child) { this.children.push(child); },
            focus() { this.focused = true; },
            scrollIntoView() { this.scrolled = true; }
        };
    }
    for (const id of [
        'delivery-quote-form', 'checkout-contacts', 'checkout-editor', 'checkout-review', 'checkout-confirm',
        'checkout-review-button', 'checkout-submit', 'checkout-lines', 'invoice-fields', 'order-heading',
        'order-delivery-step', 'order-review-step', 'payment-note', 'quote-status', 'quote-retry', 'quote-address',
        'quote-count', 'quote-before', 'quote-discount', 'quote-goods', 'quote-delivery', 'quote-total',
        'review-name', 'review-email', 'review-phone', 'review-method', 'review-address', 'review-registration', 'review-split',
        'review-Note', 'review-Invoice', 'review-payment', 'review-bank', 'payment-pending', 'payment-plan',
        'payment-choices', 'payment-deposit', 'payment-deposit-label', 'payment-deposit-help', 'payment-deposit-reason', 'payment-timing',
        'pay-split', 'pay-full', 'pay-split-amount', 'pay-full-amount', 'payment-title', 'payment-help', 'payment-contact', 'pay-bank',
        'pay-receipt', 'pay-bank-when', 'pay-receipt-when', 'pay-receipt-label', 'plan-first', 'plan-first-label',
        'plan-first-amount', 'plan-first-when', 'plan-final', 'plan-final-label', 'plan-final-amount', 'plan-final-when'
    ]) nodes[id] = node();
    for (const name of [
        'Method', 'City', 'SettlementCode', 'Address', 'AddressDetails', 'PostalCode', 'OfficeCode', 'SubmissionToken', 'QuoteToken',
        'Payment', ...(site ? ['SiteN'] : []), ...(fallback ? ['TransportFallbackToken'] : []),
        '__RequestVerificationToken', 'TermsAccepted', 'Comment', 'InvoiceRequested', 'InvoiceDetails', 'RequestSplit',
        'FirstName', 'LastName', 'Email', 'Phone', ...(guest ? ['CreateAccount', 'Password', 'ConfirmPassword'] : [])
    ]) fields[name] = Object.assign(node(), { name });
    if (guest) nodes['account-fields'] = node();
    if (site) fields.SiteN.value = '21';
    fields.Payment.value = payment;
    fields.Payment.dataset = { cashRestricted: String(restricted), bankAvailable: String(bank), storePosAvailable: String(pos) };
    nodes['payment-title'].dataset = { normal: 'Payment', balance: 'Balance' };
    nodes['payment-deposit-label'].dataset = { deposit: 'Deposit {0}% · {1}', exempt: 'Exempt' };
    nodes['payment-deposit-help'].dataset = { standard: 'Minimum', full: 'Included' };
    nodes['payment-deposit-reason'].dataset = { made: 'Items need to be made' };
    nodes['payment-help'].dataset = {
        transfer: 'Reference', unavailable: 'No bank details', receipt: 'No cash.', none: 'No method',
        cashRestricted: 'This total excludes cash.', limitNoBank: 'Cash limit, contact us.',
        chooseBank: 'Choose bank transfer.', pos: 'Use the terminal at collection.'
    };
    nodes['pay-receipt-label'].dataset = { pickup: 'На място в магазина', own: 'Team', courier: 'COD', pos: 'Store terminal' };
    nodes['pay-receipt-when'].dataset = { pickup: 'Collect', own: 'Delivery', courier: 'Courier' };
    nodes['pay-bank-when'].dataset = { advance: 'Advance', pickup: 'Before pickup', own: 'Before delivery', courier: 'Before shipping' };
    nodes['plan-first-label'].dataset = { full: 'Full transfer', deposit: 'Deposit by bank' };
    nodes['plan-first-when'].textContent = 'Before confirmation';
    nodes['plan-final-label'].dataset = { bank: 'Balance by bank', combined: 'Courier total' };
    nodes['plan-final-when'].dataset = { breakdown: 'COD {0} and shipping {1}' };
    Object.assign(nodes['pay-receipt'], { name: 'PaymentChoice', value: 'OnReceipt' });
    Object.assign(nodes['pay-bank'], { name: 'PaymentChoice', value: 'BankTransfer' });
    Object.assign(nodes['pay-split'], { name: 'TransferTiming', value: 'BankSplit' });
    Object.assign(nodes['pay-full'], { name: 'TransferTiming', value: 'BankTransfer' });
    if (fallback) {
        fields.Method.dispatchEvent = e => {
            if (e.type === 'delivery:courier') fields.TransportFallbackToken.value = e.detail || '';
        };
    }
    fields.Method.value = method;
    fields.Method.dataset = { label: 'Pickup', pickupAddress: 'Store' };
    if (Number(method) >= 2) fields.Method.dataset.destination = ['2', '4'].includes(method) ? 'office' : 'address';
    fields.SubmissionToken.value = 'submission';
    fields.__RequestVerificationToken.value = 'csrf';
    fields.TermsAccepted.required = fields.TermsAccepted.disabled = true;
    nodes['checkout-review'].hidden = nodes['checkout-confirm'].hidden = true;
    nodes['quote-delivery'].dataset.free = 'Free';
    nodes['payment-note'].dataset.default = 'Default';
    nodes['order-heading'].dataset = { editTitle: 'Delivery', reviewTitle: 'Review' };
    nodes['checkout-contacts'].querySelector = () => fields.FirstName;
    for (const id of ['review-Note', 'review-Invoice']) {
        const p = node();
        nodes[id].querySelector = selector => selector === 'p' && p;
    }
    const saving = node(), badge = node(), edit = node(), track = node();
    edit.dataset.editCheckout = 'checkout-contacts';
    nodes['quote-discount'].closest = selector => selector === '.order-saving' && saving;
    const form = nodes['delivery-quote-form'];
    form.dataset = { quoteUrl: '/Checkout/Quote', loading: 'Loading', failed: 'Failed', badPassword: 'Mismatch' };
    form.querySelector = s => fields[s.match(/name="([^"]+)/)[1]];
    form.elements = { namedItem() { throw new Error('MVC duplicate checkbox names require querySelector'); } };
    form.reportValidity = () => Object.values(fields).every(input =>
        input.disabled || (!input.error && (!input.required || !!input.value || input.checked)));
    const document = {
        createElement: node, getElementById: id => nodes[id],
        querySelectorAll: selector => selector === '[data-edit-checkout]' ? [edit, track] : [],
        querySelector: selector => ({
            '.algara-cart-btn .badge': badge, '.order-track [data-edit-checkout]': track
        })[selector]
    };
    const window = node();
    window.location = { hash, pathname: '/Checkout', search: '?lang=en' };
    window.history = {
        pushes: 0,
        pushState(state, title, url) { this.pushes++; this.state = state; window.location.hash = url; },
        replaceState(state, title, url) {
            this.state = state;
            window.location.hash = url.startsWith('#') ? url : '';
            window.location.url = url;
        }
    };
    window.scrollTo = () => {};
    vm.runInNewContext(source, {
        document, window, URLSearchParams, AbortController, Event,
        CustomEvent: class { constructor(type, data) { this.type = type; this.detail = data.detail; } },
        setTimeout(fn) { timers.add(fn); return fn; }, clearTimeout(fn) { timers.delete(fn); },
        fetch(url, options) { return new Promise(resolve => calls.push({ url, options, resolve })); }
    });
    const submit = nodes['checkout-submit'];
    return {
        fields, nodes, form, window, badge, saving, edit, track, calls, submit,
        next: nodes['checkout-review-button'], review: nodes['checkout-review'],
        post(submitter = submit) { return form.fire('submit', { submitter }); },
        change(target) { target.fire('change'); form.fire('change', { target }); },
        choose(id) {
            const radio = nodes[id];
            assert.equal(radio.disabled, false);
            for (const n of Object.values(nodes)) if (n.name === radio.name) n.checked = n === radio;
            form.fire('input', { target: radio });
            this.change(radio);
        },
        tick() { const pending = [...timers]; timers.clear(); pending.forEach(fn => fn()); },
        async respond(index, data, ok = true) {
            calls[index].resolve({ ok, json: async () => data });
            await new Promise(setImmediate);
        }
    };
}

function quote(token = 'quote', payment = {}) {
    return {
        token, goods: '30.00', delivery: '4.90', total: '34.90', itemCount: 2, beforeDiscount: '35.00', discount: '5.00',
        address: 'Resolved', payment: { choice: 'OnReceipt', bankAvailable: true, receiptAvailable: true, ...payment },
        lines: [{ name: 'Chair', variant: 'Blue', image: '/chair.jpg', quantity: 2, price: '15.00', total: '30.00', availability: 'In stock' }]
    };
}

function highQuote(choice = 'StorePos', options = {}) {
    const policy = { choice, cashRestricted: true, storePosAvailable: true, receiptAvailable: false, ...options };
    return { ...quote('verified', policy), cartCashRestricted: true, cartStorePosAvailable: true,
        goods: '5113.00', total: '5113.00', freeDelivery: true, delivery: '0.00' };
}

function selectMethod(ui, value) {
    const method = ui.fields.Method;
    method.value = value;
    method.dataset.destination = ['2', '4'].includes(value) ? 'office' : Number(value) >= 2 ? 'address' : '';
    ui.change(method);
}

for (const bank of [true, false]) {
    test('pickup at the goods threshold selects StorePos before the first quote, bank available: ' + bank, async () => {
        const ui = fixture({ restricted: true, pos: true, bank, payment: '' });
        const { nodes, fields } = ui;
        const receipt = nodes['pay-receipt'];
        assert.equal(fields.Payment.value, 'StorePos');
        assert.equal(receipt.value, 'StorePos');
        assert.ok(receipt.checked && !receipt.disabled && !nodes['pay-bank'].checked);
        assert.equal(nodes['pay-bank'].disabled, !bank);
        assert.equal(nodes['pay-receipt-label'].textContent, 'Store terminal');
        assert.equal(nodes['pay-receipt-when'].textContent, 'Collect');
        assert.equal(nodes['payment-help'].textContent, 'Use the terminal at collection.');
        assert.ok(nodes['payment-contact'].hidden && ui.next.disabled);
        ui.tick();
        assert.equal(ui.calls[0].options.body.get('Payment'), 'StorePos');
        await ui.respond(0, highQuote('StorePos', { bankAvailable: bank }));
        assert.ok(!ui.next.disabled && receipt.checked && !receipt.disabled);
        assert.equal(fields.QuoteToken.value, 'verified');
        assert.equal(nodes['plan-final-label'].textContent, 'Store terminal');
        assert.equal(nodes['plan-final-when'].textContent, 'Collect');
        ui.next.fire('click');
        assert.ok(!ui.review.hidden && nodes['review-bank'].hidden);
        assert.equal(nodes['review-payment'].textContent, 'Store terminal · 5113.00 € · Collect');
    });
}

for (const method of ['', '1', '2', '3', '4', '5']) {
    test('goods restriction blocks cash immediately on leaving pickup for method ' + method, async () => {
        const ui = fixture({ restricted: true, pos: true, payment: 'StorePos' });
        const { fields, nodes } = ui;
        ui.tick();
        selectMethod(ui, method);
        const assertBlocked = () => {
            assert.equal(fields.Payment.value, '');
            assert.ok(nodes['pay-receipt'].disabled && !nodes['pay-receipt'].checked && !nodes['pay-bank'].checked);
            assert.equal(nodes['pay-receipt'].value, 'OnReceipt');
            assert.equal(nodes['pay-receipt-label'].textContent, method === '1' ? 'Team' : 'COD');
            assert.equal(nodes['payment-help'].textContent, 'Choose bank transfer.');
            assert.ok(ui.next.disabled && nodes['payment-pending'].hidden && !nodes['pay-bank'].disabled);
            ui.tick();
            assert.equal(ui.calls.length, 1, 'No quote until an explicit bank choice');
        };
        assertBlocked();
        await ui.respond(0, { ...quote(), cartCashRestricted: false, cartStorePosAvailable: false });
        assertBlocked();
        for (const [field, value] of [['City','Town'], ['SettlementCode','12345'], ['OfficeCode','8'], ['Address','Street 2']]) {
            fields[field].value = value;
            ui.change(fields[field]);
            assertBlocked();
        }
        selectMethod(ui, '0');
        assert.equal(fields.Payment.value, 'StorePos');
        assert.ok(!nodes['pay-receipt'].disabled && nodes['pay-receipt'].checked);
        ui.tick();
        assert.equal(ui.calls[1].options.body.get('Payment'), 'StorePos');
    });
}

for (const method of ['0','1','2','5']) {
    test('restored restricted method ' + method + ' without an eligible terminal waits for bank', () => {
        const ui = fixture({ restricted: true, method, pos: method !== '0', payment: 'OnReceipt' });
        assert.equal(ui.fields.Payment.value, '');
        assert.equal(ui.nodes['payment-help'].textContent, 'Choose bank transfer.');
        assert.ok(ui.nodes['pay-receipt'].disabled && !ui.nodes['pay-receipt'].checked);
        assert.ok(!ui.nodes['pay-bank'].disabled && !ui.nodes['pay-bank'].checked);
        ui.tick();
        assert.equal(ui.calls.length, 0);
        ui.fields.City.value = 'City';
        ui.fields.SettlementCode.value = '00014';
        ui.fields.OfficeCode.value = '7';
        ui.fields.Address.value = 'Main street 4';
        ui.choose('pay-bank');
        ui.tick();
        assert.equal(ui.calls[0].options.body.get('Payment'), 'BankTransfer');
        assert.equal(ui.calls[0].options.body.get('Method'), method);
    });
}

test('no bank or terminal for a restricted basket shows contact guidance and sends no invalid quotes', () => {
    const ui = fixture({restricted: true, pos: false, bank: false});
    for (const method of ['0','1','3']) {
        selectMethod(ui, method);
        assert.equal(ui.fields.Payment.value, '');
        assert.ok(ui.nodes['pay-bank'].disabled && ui.nodes['pay-receipt'].disabled);
        assert.equal(ui.nodes['payment-help'].textContent, 'Cash limit, contact us.');
        assert.ok(!ui.nodes['payment-contact'].hidden && ui.next.disabled);
        ui.tick();
    }
    assert.equal(ui.calls.length, 0);
});

for (const choice of ['BankTransfer', 'BankSplit']) {
    test('explicit ' + choice + ' survives restricted pickup, courier and return to pickup', async () => {
        const ui = fixture({restricted: true, pos: true, payment: choice});
        const deposit = {deposit:'2556.50', rest:'2556.50', percent:'50'};
        ui.tick();
        assert.equal(ui.calls[0].options.body.get('Payment'), choice);
        await ui.respond(0, highQuote(choice, deposit));
        assert.ok(ui.nodes['pay-bank'].checked && !ui.nodes['pay-receipt'].checked);
        assert.equal(ui.nodes['pay-receipt'].value, 'StorePos');
        assert.equal(ui.nodes['pay-receipt'].disabled, false);
        assert.equal(ui.nodes['payment-help'].textContent, 'Use the terminal at collection. Reference');
        ui.fields.City.value = 'City';
        ui.fields.SettlementCode.value = '12345';
        ui.fields.OfficeCode.value = '8';
        selectMethod(ui, '2');
        assert.ok(ui.nodes['pay-bank'].checked && ui.nodes['pay-receipt'].disabled);
        ui.tick();
        assert.equal(ui.calls[1].options.body.get('Payment'), choice);
        await ui.respond(1, highQuote(choice, { ...deposit, storePosAvailable:false }));
        assert.equal(ui.nodes['pay-receipt'].value, 'OnReceipt');
        assert.equal(ui.nodes['payment-help'].textContent, 'This total excludes cash. Reference');
        selectMethod(ui, '0');
        assert.ok(ui.nodes['pay-bank'].checked && !ui.nodes['pay-receipt'].disabled && !ui.nodes['pay-receipt'].checked);
        assert.equal(ui.nodes['pay-receipt'].value, 'StorePos');
        ui.tick();
        assert.equal(ui.calls[2].options.body.get('Payment'), choice);
        await ui.respond(2, highQuote(choice, deposit));
        ui.choose('pay-receipt');
        assert.ok(ui.nodes['payment-timing'].hidden);
        ui.tick();
        assert.equal(ui.calls[3].options.body.get('Payment'), 'StorePos');
        await ui.respond(3, highQuote('StorePos', deposit));
        assert.ok(!ui.next.disabled && ui.nodes['pay-receipt'].checked);
        assert.equal(ui.nodes['plan-first-label'].textContent, 'Deposit by bank');
        assert.equal(ui.nodes['plan-final-label'].textContent, 'Store terminal');
        ui.next.fire('click');
        assert.ok(!ui.review.hidden && !ui.nodes['review-bank'].hidden);
        assert.equal(ui.nodes['review-payment'].textContent,
            'Deposit by bank · 2556.50 € · Before confirmation\nStore terminal · 2556.50 € · Collect');
    });
}

test('POS cannot satisfy a deposit without a bank account', async () => {
    const ui = fixture({restricted: true, pos: true, bank:false});
    ui.tick();
    await ui.respond(0, { ...highQuote('StorePos', { deposit:'2556.50', rest:'2556.50', percent:'50', bankAvailable:false }), token:null });
    assert.ok(ui.next.disabled && ui.nodes['payment-plan'].hidden);
    assert.ok(!ui.nodes['payment-contact'].hidden);
    assert.equal(ui.nodes['payment-help'].attributes.role, 'alert');
    assert.match(ui.nodes['payment-help'].textContent, /No bank details/);
});

test('a late increase of goods above the limit replaces cash at pickup with one new terminal price request', async () => {
    const ui = fixture();
    ui.tick();
    assert.equal(ui.calls[0].options.body.get('Payment'), 'OnReceipt');
    await ui.respond(0, { error: 'Cash limit', cashOnDeliveryLimit:true, bankAvailable:true,
        cartCashRestricted:true, cartStorePosAvailable:true });
    assert.equal(ui.fields.Payment.value, 'StorePos');
    assert.ok(ui.next.disabled && ui.nodes['pay-receipt'].checked);
    ui.tick();
    assert.equal(ui.calls[1].options.body.get('Payment'), 'StorePos');
    await ui.respond(1, highQuote());
    ui.tick();
    assert.ok(!ui.next.disabled);
    assert.equal(ui.calls.length, 2);
});

test('a goods limit discovered on a courier quote survives a new address and enables the terminal back at the store', async () => {
    const ui = fixture({method:'3'});
    ui.fields.City.value = 'City';
    ui.fields.SettlementCode.value = '12345';
    ui.fields.Address.value = 'Street 3';
    ui.tick();
    await ui.respond(0, {error:'Choose bank transfer.', cashOnDeliveryLimit:true,
        cartCashRestricted:true, cartStorePosAvailable:true, bankAvailable:true});
    assert.equal(ui.fields.Payment.value, '');
    ui.fields.Address.value = 'Street 5';
    ui.change(ui.fields.Address);
    assert.ok(ui.nodes['pay-receipt'].disabled && !ui.nodes['pay-bank'].checked);
    ui.tick();
    assert.equal(ui.calls.length, 1);
    selectMethod(ui, '0');
    ui.tick();
    assert.equal(ui.calls[1].options.body.get('Payment'), 'StorePos');
});

test('a fee-only restriction never authorizes or requires POS for a low pickup subtotal', async () => {
    const ui = fixture({method:'1'});
    ui.fields.City.value = 'City';
    ui.fields.SettlementCode.value = '12345';
    ui.fields.Address.value = 'Street 3';
    ui.tick();
    await ui.respond(0, {error:'Total too high', cashOnDeliveryLimit:true,
        cartCashRestricted:false, cartStorePosAvailable:false, bankAvailable:true});
    assert.ok(ui.nodes['pay-receipt'].disabled);
    selectMethod(ui, '0');
    assert.equal(ui.nodes['pay-receipt'].value, 'OnReceipt');
    assert.ok(!ui.nodes['pay-receipt'].disabled && ui.nodes['pay-receipt'].checked);
    ui.tick();
    assert.equal(ui.calls[1].options.body.get('Payment'), 'OnReceipt');
});

test('a lower goods quote restores ordinary receipt without replacing an explicit transfer', async () => {
    const ui = fixture({restricted:true, pos:true, payment:'BankTransfer'});
    ui.tick();
    await ui.respond(0, { ...quote('lower', {choice:'BankTransfer'}), cartCashRestricted:false, cartStorePosAvailable:false });
    assert.equal(ui.nodes['pay-receipt'].value, 'OnReceipt');
    assert.ok(!ui.nodes['pay-receipt'].disabled && ui.nodes['pay-bank'].checked);
    selectMethod(ui, '2');
    assert.ok(!ui.nodes['pay-receipt'].disabled && ui.nodes['pay-bank'].checked);
    assert.equal(ui.nodes['pay-receipt-label'].textContent, 'COD');
});

for (const restricted of [true, false]) {
    test('a server change invalidating POS restores the appropriate payment state, restricted: ' + restricted, async () => {
        const ui = fixture({restricted:true, pos:true});
        ui.tick();
        await ui.respond(0, {error:'Changed', cartCashRestricted:restricted, cartStorePosAvailable:false, bankAvailable:true});
        assert.equal(ui.fields.QuoteToken.value, '');
        assert.equal(ui.fields.Payment.value, restricted ? '' : 'OnReceipt');
        assert.equal(ui.nodes['pay-receipt'].value, 'OnReceipt');
        assert.equal(ui.nodes['pay-receipt'].disabled, restricted);
        assert.equal(ui.nodes['pay-receipt'].checked, !restricted);
        assert.ok(!ui.nodes['pay-bank'].checked && ui.next.disabled);
        ui.tick();
        if (restricted) {
            assert.equal(ui.calls.length, 1);
            assert.equal(ui.nodes['payment-help'].textContent, 'Choose bank transfer.');
        } else {
            assert.equal(ui.calls[1].options.body.get('Payment'), 'OnReceipt');
            await ui.respond(1, { ...quote('low'), cartCashRestricted:false, cartStorePosAvailable:false });
            assert.ok(!ui.next.disabled);
        }
    });
}

test('POS transport failure without a new cart policy retains the selected terminal and never switches automatically', async () => {
    const ui = fixture({restricted:true, pos:true});
    ui.tick();
    await ui.respond(0, { error: 'Temporary problem' });
    ui.tick();
    assert.equal(ui.calls.length, 1);
    assert.equal(ui.fields.Payment.value, 'StorePos');
    assert.equal(ui.nodes['quote-status'].textContent, 'Temporary problem');
    assert.ok(ui.nodes['pay-receipt'].checked && ui.next.disabled && !ui.nodes['quote-retry'].hidden);
});

test('a terminal choice cannot authorize a courier or lower-value order', async () => {
    for (const method of ['0', '3']) {
        const ui = fixture({method});
        ui.fields.City.value = 'City';
        ui.fields.SettlementCode.value = '12345';
        ui.fields.Address.value = 'Street 3';
        ui.tick();
        const invalid = method === '0' ? highQuote('StorePos', { cashRestricted:false }) : highQuote();
        await ui.respond(0, invalid);
        assert.equal(ui.fields.QuoteToken.value, '');
        assert.ok(ui.next.disabled && !ui.nodes['quote-retry'].hidden);
    }
});

test('quote sends only delivery, payment and tokens, omitting contacts, passwords and disabled values', async () => {
    const ui = fixture();
    ui.fields.Password.value = 'secret';
    ui.fields.FirstName.value = 'private';
    for (const name of ['City', 'SettlementCode', 'Address', 'PostalCode', 'OfficeCode']) {
        ui.fields[name].disabled = true;
        ui.fields[name].value = 'old';
    }
    assert.ok(ui.next.disabled && ui.submit.disabled);
    ui.tick();
    assert.equal(ui.calls.length, 1);
    const { url, options } = ui.calls[0];
    assert.equal(url, '/Checkout/Quote');
    assert.equal(options.method, 'POST');
    assert.deepEqual(Object.fromEntries(options.body), {
        Method: '0', City: '', SettlementCode: '', PostalCode: '', Address: '', OfficeCode: '',
        Payment: 'OnReceipt', SubmissionToken: 'submission', __RequestVerificationToken: 'csrf'
    });
    await ui.respond(0, quote());
    assert.equal(ui.fields.QuoteToken.value, 'quote');
    assert.equal(ui.next.disabled, false);
    assert.equal(ui.submit.disabled, true);
});

test('earlier receipt is an optional order request, never a price change or a new quote', async () => {
    const ui = fixture();
    const request = ui.fields.RequestSplit;
    request.checked = true;
    ui.change(request);
    ui.tick();
    assert.equal(ui.calls[0].options.body.has('RequestSplit'), false);
    await ui.respond(0, quote());
    ui.next.fire('click');
    assert.equal(ui.review.hidden, false);
    assert.equal(ui.nodes['review-split'].hidden, false);
    ui.fields.TermsAccepted.checked = true;
    request.checked = false;
    ui.form.fire('input', { target: request });
    ui.change(request);
    assert.equal(ui.review.hidden, false);
    assert.equal(ui.fields.TermsAccepted.checked, false);
    assert.equal(ui.nodes['review-split'].hidden, true);
    assert.equal(ui.post().prevented, true);
    ui.tick();
    assert.equal(ui.calls.length, 1);
    assert.equal(ui.nodes['quote-total'].textContent, '34.90 €');
    assert.equal(ui.fields.QuoteToken.value, 'quote');
});

test('server quote refreshes products, totals, discount, shipping, cart badge and payment schedule', async () => {
    const ui = fixture();
    const { nodes } = ui;
    ui.tick();
    await ui.respond(0, quote());
    const [image, description, total] = nodes['checkout-lines'].children[0].children;
    assert.equal(image.src, '/chair.jpg');
    assert.deepEqual(description.children.map(child => child.textContent), ['Chair', 'Blue', '2 × 15.00 €', 'In stock']);
    assert.equal(total.textContent, '30.00 €');
    assert.equal(ui.badge.textContent, 2);
    assert.equal(nodes['quote-count'].textContent, 2);
    assert.equal(nodes['quote-before'].textContent, '35.00');
    assert.equal(nodes['quote-goods'].textContent, '30.00');
    assert.equal(nodes['quote-discount'].textContent, '5.00');
    assert.equal(ui.saving.hidden, false);
    assert.equal(nodes['quote-delivery'].textContent, '4.90 €');
    assert.equal(nodes['quote-total'].textContent, '34.90 €');
    assert.ok(nodes['payment-pending'].hidden && !nodes['payment-plan'].hidden);
    assert.equal(nodes['plan-final-label'].textContent, 'На място в магазина');
    assert.equal(nodes['plan-final-amount'].textContent, '34.90 €');
    assert.ok(nodes['plan-first'].hidden && nodes['payment-help'].hidden);
    ui.form.fire('input', { target: ui.fields.SettlementCode });
    assert.equal(nodes['quote-total'].textContent, '—');
    assert.equal(nodes['quote-address'].textContent, '');
    assert.equal(nodes['payment-note'].textContent, 'Default');
    assert.ok(!nodes['payment-pending'].hidden && nodes['payment-plan'].hidden);
    ui.tick();
    await ui.respond(1, { ...quote(), discount: null, delivery: '0.00', freeDelivery: true, total: '30.00' });
    assert.equal(ui.saving.hidden, true);
    assert.equal(nodes['quote-delivery'].textContent, 'Free');
    assert.equal(nodes['quote-total'].textContent, '30.00 €');
});

test('checkout uses current manufacture quantities per line and clears shortages when stock changes', async () => {
    const ui = fixture();
    const short = quote('short', { deposit: '17.45', rest: '17.45', percent: '50' });
    const notice = '2 requested, 1 in stock and 1 to make';
    short.lines[0].manufacture = notice;
    short.lines.push({ ...quote().lines[0], name: 'Table' });
    ui.tick();
    await ui.respond(0, short);
    const rows = ui.nodes['checkout-lines'];
    const [chair, table] = rows.children;
    assert.equal(chair.children.at(-1).className, 'order-make-notice');
    assert.equal(chair.children.at(-1).textContent, notice);
    assert.equal(chair.children[1].children.at(-1).textContent, '2 × 15.00 €');
    assert.equal(table.children[1].children.at(-1).textContent, 'In stock');
    ui.form.fire('input', { target: ui.fields.SettlementCode });
    ui.tick();
    await ui.respond(1, quote());
    assert.equal(rows.children.length, 1);
    assert.equal(rows.children[0].children.length, 3);
    assert.equal(rows.children[0].children[1].children.at(-1).textContent, 'In stock');
});

test('blur on the quoted address preserves the first click on payment options', async () => {
    const ui = fixture();
    const { Method, City, Address, QuoteToken } = ui.fields;
    Method.value = '1';
    City.value = 'Sofia';
    ui.fields.SettlementCode.value = '68134';
    Address.value = 'Street 10';
    ui.form.fire('input', { target: Address });
    ui.tick();
    await ui.respond(0, quote('ready', { deposit: '17.45', rest: '17.45', percent: '50' }));
    ui.change(Address);
    assert.equal(QuoteToken.value, 'ready');
    ui.choose('pay-bank');
    ui.tick();
    assert.equal(ui.calls[1].options.body.get('Payment'), 'BankSplit');
});

test('payment changes invalidate review and reprice. Card responses are rejected', async () => {
    const ui = fixture();
    ui.tick();
    await ui.respond(0, quote());
    ui.choose('pay-bank');
    assert.ok(ui.next.disabled && ui.nodes['payment-plan'].hidden);
    assert.equal(ui.fields.QuoteToken.value, '');
    ui.tick();
    assert.equal(ui.calls[1].options.body.get('Payment'), 'BankTransfer');
    await ui.respond(1, quote('wire', { choice: 'BankTransfer' }));
    assert.ok(ui.nodes['pay-bank'].checked && ui.nodes['payment-timing'].hidden);
    assert.ok(ui.nodes['plan-final'].hidden && !ui.nodes['plan-first'].hidden);
    ui.next.fire('click');
    assert.equal(ui.nodes['review-payment'].textContent, 'Full transfer · 34.90 € · Before confirmation');
    assert.equal(ui.nodes['review-bank'].hidden, false);
    ui.fields.TermsAccepted.checked = true;
    ui.choose('pay-receipt');
    assert.ok(ui.review.hidden && ui.submit.disabled);
    assert.equal(ui.fields.TermsAccepted.checked, false);
    ui.tick();
    assert.equal(ui.calls[2].options.body.get('Payment'), 'OnReceipt');
    await ui.respond(2, quote('invalid', { choice: 'OnlineCard' }));
    assert.ok(ui.next.disabled && !ui.nodes['quote-retry'].hidden);
    assert.equal(ui.fields.QuoteToken.value, '');
});

test('courier collects only the remainder and split or full bank transfers use the amounts in the quote', async () => {
    const ui = fixture();
    const { nodes, fields } = ui;
    const plan = { deposit: '17,46', percent: '50', rest: '17,45' };
    const priced = choice => ({ ...quote(choice, { ...plan, choice }), total: '34,91' });
    fields.Method.value = '5';
    fields.City.value = 'Sofia';
    ui.fields.SettlementCode.value = '68134';
    fields.Address.value = 'A street';
    ui.change(fields.Method);
    ui.tick();
    await ui.respond(0, priced('OnReceipt'));
    assert.equal(nodes['payment-deposit-label'].textContent, 'Deposit 50% · 17,46 €');
    assert.equal(nodes['payment-title'].textContent, 'Balance');
    assert.equal(nodes['plan-final-label'].textContent, 'COD');
    assert.equal(nodes['plan-final-amount'].textContent, '17,45 €');
    assert.equal(nodes['payment-help'].textContent, 'Reference');
    ui.choose('pay-bank');
    ui.tick();
    assert.equal(ui.calls[1].options.body.get('Payment'), 'BankSplit');
    await ui.respond(1, priced('BankSplit'));
    assert.ok(!nodes['payment-timing'].disabled && nodes['pay-split'].checked);
    assert.equal(nodes['pay-split-amount'].textContent, '17,46 €');
    assert.equal(nodes['pay-full-amount'].textContent, '34,91 €');
    assert.equal(nodes['review-payment'].textContent,
        'Deposit by bank · 17,46 € · Before confirmation\nBalance by bank · 17,45 € · Before shipping');
    ui.choose('pay-full');
    ui.tick();
    assert.equal(ui.calls[2].options.body.get('Payment'), 'BankTransfer');
    await ui.respond(2, priced('BankTransfer'));
    assert.ok(nodes['pay-full'].checked && nodes['plan-final'].hidden);
    assert.equal(nodes['payment-deposit-help'].textContent, 'Included');
    assert.equal(nodes['plan-first-amount'].textContent, '34,91 €');
    ui.choose('pay-split');
    ui.tick();
    ui.choose('pay-receipt');
    ui.tick();
    await ui.respond(4, priced('OnReceipt'));
    await ui.respond(3, priced('BankSplit'));
    assert.equal(fields.Payment.value, 'OnReceipt');
    assert.equal(fields.QuoteToken.value, 'OnReceipt');
    assert.equal(nodes['plan-final-label'].textContent, 'COD');
});

test('site changes recalculate deposit exemption and a full minimum leaves no balance choices', async () => {
    const ui = fixture({ guest: false, site: true });
    ui.fields.Method.value = '1';
    ui.fields.City.value = 'Plovdiv';
    ui.fields.SettlementCode.value = '56784';
    ui.change(ui.fields.Method);
    ui.tick();
    assert.equal(ui.calls[0].options.body.get('SiteN'), '21');
    await ui.respond(0, quote('exempt', { exempt: true }));
    assert.equal(ui.nodes['plan-final-label'].textContent, 'Team');
    assert.equal(ui.nodes['payment-deposit-label'].textContent, 'Exempt');
    assert.ok(!ui.nodes['payment-deposit'].hidden && ui.nodes['plan-first'].hidden);
    ui.fields.SiteN.value = '23';
    ui.change(ui.fields.SiteN);
    assert.ok(ui.next.disabled && ui.nodes['payment-plan'].hidden);
    ui.tick();
    assert.equal(ui.calls[1].options.body.get('SiteN'), '23');
    await ui.respond(1, quote('full', { choice: 'BankTransfer', deposit: '34.90', percent: '100', rest: null }));
    assert.ok(ui.nodes['payment-choices'].hidden && ui.nodes['payment-timing'].disabled);
    assert.equal(ui.fields.Payment.value, 'BankTransfer');
    assert.equal(ui.nodes['plan-first-amount'].textContent, '34.90 €');
    assert.ok(ui.nodes['plan-final'].hidden && !ui.next.disabled);
});

test('missing bank instructions disable only bank choices unless a deposit is required', async () => {
    const ui = fixture();
    ui.tick();
    await ui.respond(0, quote('cash', { bankAvailable: false }));
    assert.ok(ui.nodes['pay-bank'].disabled && !ui.next.disabled);
    assert.ok(!ui.nodes['payment-help'].hidden);
    assert.equal(ui.nodes['payment-help'].textContent, 'No bank details');
    ui.form.fire('input', { target: ui.fields.SettlementCode });
    ui.tick();
    await ui.respond(1, quote(null, { bankAvailable: false, percent: '50', deposit: '17.45', rest: '17.45' }));
    assert.equal(ui.nodes['payment-help'].attributes.role, 'alert');
    assert.equal(ui.nodes['quote-status'].textContent, 'No bank details');
    assert.equal(ui.nodes['payment-deposit-help'].textContent, 'Minimum');
    assert.ok(ui.next.disabled && !ui.nodes['quote-retry'].hidden && ui.nodes['pay-bank'].disabled);
    assert.ok(ui.nodes['payment-plan'].hidden);
    assert.equal(ui.fields.QuoteToken.value, '');
    ui.nodes['quote-retry'].fire('click');
    ui.tick();
    await ui.respond(2, quote('restored', { percent: '50', deposit: '17.45', rest: '17.45' }));
    assert.ok(!ui.next.disabled && !ui.nodes['pay-bank'].disabled);
});

test('disabled cash on receipt is explained and no active method blocks review', async () => {
    const ui = fixture();
    ui.tick();
    await ui.respond(0, quote('bank', { choice: 'BankTransfer', receiptAvailable: false }));
    assert.ok(ui.nodes['pay-receipt'].disabled && ui.nodes['pay-bank'].checked);
    assert.ok(!ui.next.disabled);
    assert.equal(ui.fields.Payment.value, 'BankTransfer');
    assert.equal(ui.nodes['payment-help'].textContent, 'No cash. Reference');
    ui.form.fire('input', { target: ui.fields.SettlementCode });
    ui.tick();
    await ui.respond(1, quote(null, { receiptAvailable: false, bankAvailable: false }));
    assert.ok(ui.next.disabled && ui.nodes['pay-receipt'].disabled && ui.nodes['pay-bank'].disabled);
    assert.equal(ui.nodes['quote-status'].textContent, 'No method');
    assert.equal(ui.fields.QuoteToken.value, '');
});

test('delivery changes abort pending quotes and ignore late responses including their totals', async () => {
    const ui = fixture();
    ui.tick();
    ui.fields.City.value = 'Other';
    ui.form.fire('input', { target: ui.fields.City });
    ui.tick();
    assert.equal(ui.calls[0].options.signal.aborted, true);
    await ui.respond(1, quote('new'));
    await ui.respond(0, { ...quote('old'), total: '100.00' });
    assert.equal(ui.fields.QuoteToken.value, 'new');
    assert.equal(ui.nodes['quote-total'].textContent, '34.90 €');
    ui.next.fire('click');
    ui.fields.TermsAccepted.checked = true;
    ui.fields.Method.value = '';
    ui.change(ui.fields.Method);
    assert.equal(ui.fields.QuoteToken.value, '');
    assert.ok(ui.review.hidden && ui.next.disabled && ui.submit.disabled);
    assert.equal(ui.fields.TermsAccepted.checked, false);
    ui.tick();
    assert.equal(ui.calls.length, 2, 'missing carrier must not quote as pickup');
});

test('courier refusal allows an explicit switch to own transport without a deposit for stocked goods', async () => {
    const ui = fixture({ fallback: true });
    const { Method, City, Address, SettlementCode, TransportFallbackToken, QuoteToken } = ui.fields;
    Method.value = '3';
    Method.dataset.destination = 'address';
    City.value = 'Plovdiv';
    SettlementCode.value = '56784';
    Address.value = 'Street 3';
    ui.change(Method);
    ui.tick();
    assert.equal(ui.calls[0].options.body.has('TransportFallbackToken'), false);
    await ui.respond(0, { error: 'Rejected', transportFallbackToken: 'grant' });
    assert.equal(TransportFallbackToken.value, 'grant');
    assert.equal(Method.value, '3');
    assert.equal(QuoteToken.value, '');
    assert.equal(ui.nodes['quote-status'].textContent, 'Rejected');
    assert.ok(ui.next.disabled && !ui.nodes['quote-retry'].hidden);
    ui.tick();
    assert.equal(ui.calls.length, 1);
    Method.value = '1';
    Method.dataset.destination = '';
    ui.change(Method);
    ui.tick();
    assert.equal(ui.calls[1].options.body.get('TransportFallbackToken'), 'grant');
    assert.equal(ui.calls[1].options.body.get('SettlementCode'), '56784');
    assert.equal(ui.calls[1].options.body.get('Method'), '1');
    await ui.respond(1, quote('own', { bankAvailable: false }));
    assert.equal(TransportFallbackToken.value, 'grant');
    assert.equal(QuoteToken.value, 'own');
    assert.ok(ui.nodes['payment-deposit'].hidden && ui.nodes['plan-first'].hidden);
    assert.ok(ui.nodes['pay-bank'].disabled && ui.nodes['pay-receipt'].checked);
    assert.equal(ui.nodes['plan-final-label'].textContent, 'Team');
    assert.equal(ui.nodes['plan-final-amount'].textContent, '34.90 €');
    assert.ok(!ui.next.disabled);
    Method.value = '3';
    Method.dataset.destination = 'address';
    ui.change(Method);
    ui.tick();
    await ui.respond(2, quote('recovered'));
    assert.equal(TransportFallbackToken.value, '');
    assert.equal(QuoteToken.value, 'recovered');
});

for (const action of ['retry', 'payment', 'address', 'postal', 'office', 'site']) {
    test('another courier request immediately clears the previous grant on ' + action, async () => {
        const ui = fixture({ fallback: true, site: true });
        const { Method, City, Address, SettlementCode, PostalCode, OfficeCode, SiteN, TransportFallbackToken } = ui.fields;
        Method.value = action === 'office' ? '2' : '3';
        Method.dataset.destination = action === 'office' ? 'office' : 'address';
        City.value = 'Plovdiv';
        SettlementCode.value = '56784';
        Address.value = 'Street 3';
        OfficeCode.value = '7';
        ui.change(Method);
        ui.tick();
        await ui.respond(0, { error: 'Rejected', transportFallbackToken: 'grant' });
        assert.equal(TransportFallbackToken.value, 'grant');
        if (action === 'retry') ui.nodes['quote-retry'].fire('click');
        if (action === 'payment') ui.choose('pay-bank');
        if (action === 'address') { Address.value = 'Street 4'; ui.change(Address); }
        if (action === 'postal') { PostalCode.value = '4000'; ui.change(PostalCode); }
        if (action === 'office') { OfficeCode.value = '12'; ui.change(OfficeCode); }
        if (action === 'site') { SiteN.value = '22'; ui.change(SiteN); }
        assert.equal(TransportFallbackToken.value, '');
        assert.equal(ui.calls.length, 1);
        ui.tick();
        assert.equal(ui.calls[1].options.body.has('TransportFallbackToken'), false);
        await ui.respond(1, { error: 'Technical failure' });
        assert.equal(TransportFallbackToken.value, '');
        assert.equal(ui.nodes['quote-status'].textContent, 'Technical failure');
    });
}

for (const mode of ['office', 'address']) {
    for (const bankAvailable of [true, false]) {
        test('Econt ' + mode + ' COD limit requires a fresh explicit payment choice, bank available: ' + bankAvailable, async () => {
            const ui = fixture({ fallback: true });
            const { Method, City, Address, SettlementCode, OfficeCode, Payment, TransportFallbackToken, QuoteToken } = ui.fields;
            const bank = ui.nodes['pay-bank'], cash = ui.nodes['pay-receipt'];
            Method.value = mode === 'office' ? '2' : '3';
            Method.dataset.destination = mode;
            City.value = 'Plovdiv';
            SettlementCode.value = '56784';
            Address.value = 'Street 3';
            OfficeCode.value = '123';
            ui.change(Method);
            ui.tick();
            const error = bankAvailable ? 'COD limit, choose bank' : 'COD limit, contact store';
            await ui.respond(0, { error, cashOnDeliveryLimit: true, bankAvailable, transportFallbackToken: 'not-a-refusal' });
            assert.equal(TransportFallbackToken.value, '');
            assert.equal(QuoteToken.value, '');
            assert.equal(Payment.value, 'OnReceipt');
            assert.ok(ui.next.disabled && ui.submit.disabled && ui.review.hidden);
            assert.ok(ui.post().prevented);
            assert.ok(!bank.checked && !cash.checked && cash.disabled);
            assert.equal(bank.disabled, !bankAvailable);
            assert.equal(ui.nodes['payment-contact'].hidden, bankAvailable);
            assert.ok(!ui.nodes['payment-choices'].hidden && ui.nodes['payment-timing'].hidden);
            assert.ok(ui.nodes['quote-retry'].hidden && ui.nodes['payment-pending'].hidden && ui.nodes['payment-plan'].hidden);
            assert.equal(ui.nodes['quote-status'].textContent, error);
            assert.equal(ui.nodes['payment-help'].textContent, error);
            assert.equal(ui.nodes['payment-help'].hidden, false);
            ui.tick();
            assert.equal(ui.calls.length, 1, 'No automatic switch or retry');
            if (bankAvailable) {
                ui.choose('pay-bank');
                assert.ok(ui.next.disabled && ui.nodes['payment-help'].hidden);
                assert.equal(ui.nodes['quote-status'].textContent, '');
                ui.tick();
                const body = ui.calls[1].options.body;
                assert.equal(body.get('Payment'), 'BankTransfer');
                assert.equal(body.get('Method'), mode === 'office' ? '2' : '3');
                assert.equal(body.get('SettlementCode'), '56784');
                assert.equal(body.has('TransportFallbackToken'), false);
                await ui.respond(1, quote('prepaid', {choice: 'BankTransfer', receiptAvailable: false}));
                assert.equal(QuoteToken.value, 'prepaid');
                assert.ok(bank.checked && !ui.next.disabled);
                ui.next.fire('click');
                assert.equal(ui.review.hidden, false);
            } else {
                Method.value = '0';
                Method.dataset.destination = '';
                ui.change(Method);
                ui.tick();
                await ui.respond(1, quote('pickup', { bankAvailable: false }));
                assert.ok(!cash.disabled && cash.checked && !ui.next.disabled);
                assert.equal(ui.nodes['quote-status'].textContent, '');
            }
        });
    }
}

for (const mode of ['pickup', 'own', 'office', 'address']) {
    for (const available of [true, false]) {
        test('store cash limit for ' + mode + ' with bank available: ' + available, async () => {
            const ui = fixture({ fallback: mode === 'own' });
            const { Method, City, Address, SettlementCode, OfficeCode, Payment, QuoteToken } = ui.fields;
            const { nodes } = ui;
            const bank = nodes['pay-bank'], cash = nodes['pay-receipt'];
            Method.value = { pickup: '0', own: '1', office: '2', address: '5' }[mode];
            Method.dataset.destination = ['office', 'address'].includes(mode) ? mode : '';
            if (mode !== 'pickup') {
                City.value = 'Plovdiv';
                SettlementCode.value = '56784';
                if (mode === 'office') OfficeCode.value = '123';
                else Address.value = 'Street 3';
            }
            if (mode === 'own') ui.fields.TransportFallbackToken.value = 'selected-alternative';
            ui.change(Method);
            ui.tick();
            const error = available ? 'Cash limit, choose bank.' : 'Cash limit, contact us.';
            await ui.respond(0, { error, cashOnDeliveryLimit: true, bankAvailable: available });
            assert.equal(Payment.value, 'OnReceipt');
            assert.ok(!bank.checked && !cash.checked && cash.disabled);
            assert.equal(bank.disabled, !available);
            assert.equal(nodes['payment-contact'].hidden, available);
            assert.equal(nodes['payment-help'].textContent, error);
            assert.equal(nodes['quote-status'].textContent, error);
            assert.ok(nodes['quote-retry'].hidden && nodes['payment-pending'].hidden && ui.next.disabled);
            assert.equal(QuoteToken.value, '');
            ui.tick();
            assert.equal(ui.calls.length, 1, 'No automatic transfer');
            if (!available) {
                ui.change(Method);
                assert.ok(nodes['payment-contact'].hidden && nodes['payment-help'].hidden);
                ui.tick();
                await ui.respond(1, quote('below-limit', {bankAvailable: false}));
                assert.ok(!cash.disabled && cash.checked && !ui.next.disabled);
                return;
            }

            ui.choose('pay-bank');
            ui.tick();
            const body = ui.calls[1].options.body;
            assert.equal(body.get('Payment'), 'BankTransfer');
            assert.equal(body.get('Method'), Method.value);
            if (mode === 'own') assert.equal(body.get('TransportFallbackToken'), 'selected-alternative');
            const policy = { choice: 'BankTransfer', receiptAvailable: false, cashRestricted: true };
            if (mode === 'own') Object.assign(policy, { percent: '50', deposit: '17.45', rest: '17.45' });
            await ui.respond(1, quote('bank', policy));
            assert.ok(bank.checked && !bank.disabled && cash.disabled && !cash.checked && !ui.next.disabled);
            assert.equal(nodes['payment-help'].textContent, 'This total excludes cash. Reference');
            assert.ok(!nodes['payment-help'].hidden && nodes['payment-contact'].hidden);
            assert.equal(nodes['quote-status'].textContent, '');
            assert.equal(QuoteToken.value, 'bank');
            if (mode === 'own') {
                assert.ok(!nodes['payment-timing'].hidden && nodes['pay-full'].checked);
                ui.choose('pay-split');
                ui.tick();
                assert.equal(ui.calls[2].options.body.get('Payment'), 'BankSplit');
                await ui.respond(2, quote('parts', { ...policy, choice: 'BankSplit' }));
                assert.ok(nodes['pay-split'].checked && cash.disabled && !ui.next.disabled);
                assert.equal(nodes['payment-help'].textContent, 'This total excludes cash. Reference');
                assert.equal(nodes['plan-final-label'].textContent, 'Balance by bank');
            }
            ui.next.fire('click');
            assert.ok(!ui.review.hidden && !nodes['review-bank'].hidden);
        });
    }
}

test('general limit in a blocked quote uses store contact guidance instead of the generic payment error', async () => {
    const ui = fixture();
    ui.tick();
    await ui.respond(0, quote(null, { cashRestricted: true, bankAvailable: false, receiptAvailable: false }));
    assert.equal(ui.nodes['payment-help'].textContent, 'Cash limit, contact us.');
    assert.ok(ui.next.disabled && !ui.nodes['payment-contact'].hidden);
});

test('late COD limit cannot disable receipt payment after switching to pickup', async () => {
    const ui = fixture();
    const { Method, City, Address, SettlementCode } = ui.fields;
    Method.value = '3';
    Method.dataset.destination = 'address';
    City.value = 'Plovdiv';
    SettlementCode.value = '56784';
    Address.value = 'Main street 4';
    ui.change(Method);
    ui.tick();
    Method.value = '0';
    Method.dataset.destination = '';
    ui.change(Method);
    ui.tick();
    await ui.respond(1, quote('pickup'));
    await ui.respond(0, { error: 'Stale limit', cashOnDeliveryLimit: true, bankAvailable: false });
    assert.equal(ui.nodes['quote-status'].textContent, '');
    assert.equal(ui.fields.QuoteToken.value, 'pickup');
    assert.ok(ui.nodes['pay-receipt'].checked && !ui.nodes['pay-receipt'].disabled && !ui.next.disabled);
});

test('outdated courier rejection cannot authorize delivery to a new settlement', async () => {
    const ui = fixture({ fallback: true });
    const { Method, City, Address, SettlementCode, TransportFallbackToken } = ui.fields;
    Method.value = '5';
    Method.dataset.destination = 'address';
    City.value = 'Ablanitsa';
    SettlementCode.value = '00014';
    Address.value = 'Street 3';
    ui.change(Method);
    ui.tick();
    SettlementCode.value = '00028';
    ui.change(SettlementCode);
    ui.tick();
    await ui.respond(1, { error: 'Invalid address' });
    await ui.respond(0, { error: 'Late failure', transportFallbackToken: 'obsolete' });
    assert.equal(TransportFallbackToken.value, '');
    assert.equal(ui.nodes['quote-status'].textContent, 'Invalid address');
    assert.equal(ui.next.disabled, true);
});

test('office delivery waits for office, ignores hidden address and reviews the resolved office', async () => {
    const ui = fixture();
    const { Method, City, Address, OfficeCode } = ui.fields;
    Method.value = '2';
    Method.dataset = { label: 'Econt · Office', destination: 'office' };
    City.value = 'Plovdiv';
    ui.fields.SettlementCode.value = '56784';
    Address.value = 'Previous street';
    Address.disabled = true;
    ui.change(Method);
    ui.tick();
    assert.equal(ui.calls.length, 0);
    OfficeCode.value = '42';
    ui.change(OfficeCode);
    ui.tick();
    assert.equal(ui.calls[0].options.body.get('SettlementCode'), '56784');
    assert.equal(ui.calls[0].options.body.get('OfficeCode'), '42');
    assert.equal(ui.calls[0].options.body.get('Address'), '');
    await ui.respond(0, quote());
    ui.next.fire('click');
    assert.equal(ui.nodes['review-method'].textContent, 'Econt · Office');
    assert.equal(ui.nodes['review-address'].textContent, 'Plovdiv · Resolved');
    assert.equal(ui.nodes['review-payment'].textContent, 'Courier total · 34.90 € · COD 30.00 € and shipping 4.90 €');
});

test('courier address quote waits for street and city, review includes extra directions', async () => {
    const ui = fixture();
    const { Method, City, PostalCode, Address, AddressDetails, OfficeCode } = ui.fields;
    Method.value = '5';
    Method.dataset = { label: 'Speedy · Address', destination: 'address' };
    PostalCode.value = '4000';
    AddressDetails.value = ' Floor 1 ';
    OfficeCode.disabled = true;
    OfficeCode.value = '42';
    ui.change(Method);
    ui.tick();
    City.value = 'Plovdiv';
    ui.fields.SettlementCode.value = '56784';
    ui.change(City);
    ui.tick();
    assert.equal(ui.calls.length, 0);
    Address.value = ' Street 7 ';
    ui.change(Address);
    ui.tick();
    assert.equal(ui.calls[0].options.body.get('OfficeCode'), '');
    assert.equal(ui.calls[0].options.body.get('Address'), 'Street 7');
    assert.equal(ui.calls[0].options.body.get('SettlementCode'), '56784');
    await ui.respond(0, quote());
    ui.next.fire('click');
    assert.equal(ui.nodes['review-address'].textContent, 'Plovdiv, 4000, Street 7, Floor 1');
});

for (const method of ['1', '2', '3', '4', '5']) {
    test('method ' + method + ' quotes only after explicit selection and invalidates when selected code changes', async () => {
        const ui = fixture();
        const { Method, City, Address, SettlementCode, OfficeCode, QuoteToken } = ui.fields;
        Method.value = method;
        Method.dataset.destination = ['2', '4'].includes(method) ? 'office' : 'address';
        City.value = 'Banya';
        Address.value = 'Street 12';
        OfficeCode.value = '42';
        ui.change(Method);
        ui.tick();
        assert.equal(ui.calls.length, 0);
        SettlementCode.value = '01234';
        ui.form.fire('input', { target: SettlementCode });
        ui.tick();
        assert.equal(ui.calls[0].options.body.get('SettlementCode'), '01234');
        assert.equal(ui.calls[0].options.body.get('City'), 'Banya');
        await ui.respond(0, quote('first'));
        ui.next.fire('click');
        assert.match(ui.nodes['review-address'].textContent, /^Banya(, Street 12| · Resolved)$/);
        SettlementCode.value = '12345';
        ui.form.fire('input', { target: SettlementCode });
        assert.equal(QuoteToken.value, '');
        assert.equal(ui.review.hidden, true);
        ui.tick();
        assert.equal(ui.calls[1].options.body.get('SettlementCode'), '12345');
    });
}

test('own transport for stocked items keeps the full transfer optional and skips the deposit step', async () => {
    const ui = fixture();
    const { nodes, fields } = ui;
    fields.Method.value = '1';
    fields.City.value = 'Plovdiv';
    fields.SettlementCode.value = '56784';
    fields.Address.value = 'Street 3';
    ui.change(fields.Method);
    ui.tick();
    await ui.respond(0, quote('own'));
    assert.equal(fields.Payment.value, 'OnReceipt');
    assert.ok(nodes['payment-deposit'].hidden && nodes['payment-timing'].hidden);
    assert.equal(nodes['payment-deposit-reason'].textContent, '');
    assert.equal(nodes['plan-final-amount'].textContent, '34.90 €');
    ui.choose('pay-bank');
    ui.tick();
    assert.equal(ui.calls[1].options.body.get('Payment'), 'BankTransfer');
    await ui.respond(1, quote('bank', { choice: 'BankTransfer' }));
    assert.ok(nodes['payment-timing'].hidden && nodes['payment-deposit'].hidden && nodes['plan-final'].hidden);
    assert.equal(nodes['plan-first-amount'].textContent, '34.90 €');
    assert.ok(!ui.next.disabled);
});

test('own transport with a made-to-order unit shows manufacture as the reason for the deposit', async () => {
    const ui = fixture();
    const { nodes, fields } = ui;
    fields.Method.value = '1';
    fields.City.value = 'Plovdiv';
    fields.SettlementCode.value = '56784';
    fields.Address.value = 'Street 3';
    ui.change(fields.Method);
    ui.tick();
    const mixed = quote('mixed', { deposit: '17.45', percent: '50', rest: '17.45' });
    mixed.lines[0].availability = 'One in stock, one to make';
    await ui.respond(0, mixed);
    assert.ok(!nodes['payment-deposit'].hidden && !nodes['plan-first'].hidden);
    assert.equal(nodes['payment-deposit-reason'].textContent, 'Items need to be made');
    assert.equal(nodes['payment-deposit-label'].textContent, 'Deposit 50% · 17.45 €');
    assert.equal(nodes['plan-final-label'].textContent, 'Team');
    assert.equal(nodes['plan-final-amount'].textContent, '17.45 €');
});

test('own transport quotes from city but needs address for review', async () => {
    const ui = fixture();
    ui.fields.Method.value = '1';
    ui.fields.City.value = 'Plovdiv';
    ui.fields.SettlementCode.value = '56784';
    ui.change(ui.fields.Method);
    ui.tick();
    assert.equal(ui.calls.length, 1);
    assert.equal(ui.fields.Address.required, true);
    await ui.respond(0, quote());
    assert.equal(ui.next.disabled, false);
    ui.next.fire('click');
    assert.equal(ui.review.hidden, true);
    ui.fields.Method.value = '0';
    ui.change(ui.fields.Method);
    assert.equal(ui.fields.Address.required, false);
});

test('server, HTTP and incomplete quote failures block review until successful retry', async () => {
    const ui = fixture();
    ui.tick();
    await ui.respond(0, { error: 'Unavailable' });
    assert.equal(ui.nodes['quote-status'].textContent, 'Unavailable');
    assert.equal(ui.fields.QuoteToken.value, '');
    for (const [data, ok] of [[{}, false], [{ ...quote(), lines: [] }, true], [quote(null), true]]) {
        assert.ok(ui.next.disabled && ui.submit.disabled);
        assert.equal(ui.nodes['quote-retry'].hidden, false);
        ui.nodes['quote-retry'].fire('click');
        ui.tick();
        await ui.respond(ui.calls.length - 1, data, ok);
        assert.equal(ui.nodes['quote-status'].textContent, 'Failed');
        assert.equal(ui.fields.QuoteToken.value, '');
    }
    ui.nodes['quote-retry'].fire('click');
    ui.tick();
    await ui.respond(4, quote());
    assert.equal(ui.next.disabled, false);
    assert.equal(ui.nodes['quote-retry'].hidden, true);
});

test('guest optional fields enforce matching passwords, show review notes and clear when deselected', async () => {
    const ui = fixture();
    const { CreateAccount, Password, ConfirmPassword, InvoiceRequested, InvoiceDetails, Comment } = ui.fields;
    assert.ok(ui.nodes['account-fields'].hidden && ui.nodes['invoice-fields'].hidden);
    for (const check of [CreateAccount, InvoiceRequested]) {
        check.checked = true;
        ui.change(check);
    }
    assert.equal(ui.nodes['account-fields'].hidden, false);
    assert.equal(ui.nodes['invoice-fields'].hidden, false);
    assert.ok(Password.required && ConfirmPassword.required && InvoiceDetails.required);
    Password.value = 'private';
    ConfirmPassword.value = 'another';
    InvoiceDetails.value = 'Company';
    Comment.value = ' Call ahead ';
    ui.tick();
    await ui.respond(0, quote());
    ui.next.fire('click');
    assert.equal(ConfirmPassword.error, 'Mismatch');
    assert.equal(ui.review.hidden, true);
    ConfirmPassword.value = Password.value;
    ui.form.fire('input', { target: ConfirmPassword });
    assert.equal(ConfirmPassword.error, '');
    ui.next.fire('click');
    assert.equal(ui.review.hidden, false);
    assert.equal(ui.nodes['review-registration'].hidden, false);
    assert.equal(ui.nodes['review-Invoice'].querySelector('p').textContent, 'Company');
    assert.equal(ui.nodes['review-Note'].querySelector('p').textContent, 'Call ahead');
    ui.track.fire('click');
    for (const check of [CreateAccount, InvoiceRequested]) {
        check.checked = false;
        ui.change(check);
    }
    for (const input of [Password, ConfirmPassword, InvoiceDetails]) {
        assert.equal(input.value, '');
        assert.equal(input.disabled, true);
        assert.equal(input.required, false);
    }
    ui.next.fire('click');
    assert.ok(ui.nodes['review-registration'].hidden && ui.nodes['review-Invoice'].hidden);
});

test('edit returns to contacts, resets consent, retains quote and refreshes the next review', async () => {
    const ui = fixture();
    const { FirstName, LastName, Email, Phone, TermsAccepted } = ui.fields;
    FirstName.value = ' Anna ';
    LastName.value = 'Smith';
    Email.value = 'customer@example.com';
    Phone.value = '12345678';
    ui.tick();
    await ui.respond(0, quote());
    ui.next.fire('click');
    assert.equal(ui.window.location.hash, '#review');
    assert.equal(ui.nodes['order-heading'].textContent, 'Review');
    assert.equal(ui.nodes['order-review-step'].attributes['aria-current'], 'step');
    assert.equal(ui.nodes['review-name'].textContent, 'Anna Smith');
    assert.equal(ui.nodes['review-email'].textContent, Email.value);
    assert.equal(ui.nodes['review-phone'].textContent, Phone.value);
    assert.equal(ui.nodes['review-address'].textContent, 'Store');
    assert.ok(ui.nodes['checkout-editor'].hidden && ui.nodes['review-Note'].hidden);
    assert.equal(ui.nodes['checkout-confirm'].hidden, false);
    assert.equal(TermsAccepted.disabled, false);
    TermsAccepted.checked = true;
    ui.change(TermsAccepted);
    assert.equal(ui.review.hidden, false);
    ui.edit.fire('click');
    assert.equal(ui.window.location.url, '/Checkout?lang=en');
    assert.ok(ui.review.hidden && ui.nodes['checkout-confirm'].hidden && ui.submit.disabled);
    assert.ok(ui.nodes['checkout-contacts'].scrolled && FirstName.focused);
    assert.equal(ui.nodes['order-delivery-step'].attributes['aria-current'], 'step');
    assert.equal(ui.nodes['order-heading'].textContent, 'Delivery');
    assert.equal(TermsAccepted.checked, false);
    assert.equal(TermsAccepted.disabled, true);
    FirstName.value = 'Maria';
    ui.form.fire('input', { target: FirstName });
    ui.tick();
    assert.equal(ui.calls.length, 1);
    ui.next.fire('click');
    assert.equal(ui.nodes['review-name'].textContent, 'Maria Smith');
    assert.equal(ui.window.location.hash, '#review');
    assert.equal(ui.window.history.pushes, 1);
    assert.equal(ui.post().prevented, true);
});

test('signed-in checkout reviews the fixed or selected company site without registration controls', async () => {
    const ui = fixture({ guest: false });
    ui.nodes['review-site'] = {};
    ui.nodes['checkout-site-name'] = { textContent: 'Fixed site' };
    ui.tick();
    await ui.respond(0, quote());
    ui.next.fire('click');
    assert.equal(ui.nodes['review-site'].textContent, 'Fixed site');
    assert.equal(ui.nodes['review-registration'].hidden, true);
    ui.track.fire('click');
    delete ui.nodes['checkout-site-name'];
    ui.fields.SiteN = { selectedOptions: [{ textContent: 'Selected site' }] };
    ui.next.fire('click');
    assert.equal(ui.nodes['review-site'].textContent, 'Selected site');
});

test('submission requires quote, review, terms and final button, and only posts once', async () => {
    const ui = fixture();
    assert.equal(ui.post().prevented, true);
    ui.tick();
    await ui.respond(0, quote());
    assert.equal(ui.post().prevented, true);
    ui.next.fire('click');
    assert.equal(ui.post().prevented, true);
    ui.fields.TermsAccepted.checked = true;
    assert.equal(ui.post(null).prevented, true);
    assert.equal(ui.post(ui.next).prevented, true);
    ui.fields.QuoteToken.value = '';
    assert.equal(ui.post().prevented, true);
    ui.fields.QuoteToken.value = 'quote';
    assert.equal(ui.post().prevented, false);
    assert.equal(ui.submit.disabled, true);
    assert.equal(ui.post().prevented, true);
});

test('history and cached page restoration cannot bypass review or reuse submitted quotes', async () => {
    const ui = fixture({ hash: '#review' });
    assert.ok(ui.review.hidden && ui.fields.TermsAccepted.disabled);
    assert.equal(ui.window.location.hash, '');
    ui.tick();
    await ui.respond(0, quote());
    ui.next.fire('click');
    ui.fields.TermsAccepted.checked = true;
    ui.window.location.hash = '';
    ui.window.fire('popstate');
    assert.equal(ui.review.hidden, true);
    assert.equal(ui.fields.TermsAccepted.checked, false);
    ui.next.fire('click');
    ui.fields.TermsAccepted.checked = true;
    assert.equal(ui.post().prevented, false);
    ui.window.fire('pageshow', { persisted: true });
    assert.ok(ui.review.hidden && ui.next.disabled && ui.submit.disabled);
    assert.equal(ui.fields.QuoteToken.value, '');
    assert.equal(ui.fields.TermsAccepted.checked, false);
    ui.tick();
    await ui.respond(1, quote('fresh'));
    ui.next.fire('click');
    assert.equal(ui.review.hidden, false);
    assert.equal(ui.fields.QuoteToken.value, 'fresh');
});
