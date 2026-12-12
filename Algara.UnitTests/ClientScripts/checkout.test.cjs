const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const vm = require('node:vm');
const source = fs.readFileSync(require('node:path').join(__dirname, '../../Algara.Web/wwwroot/js/checkout.js'), 'utf8');

function fixture({ guest = true, hash = '' } = {}) {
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
        'quote-google', 'quote-count', 'quote-before', 'quote-discount', 'quote-goods', 'quote-delivery', 'quote-total',
        'review-name', 'review-email', 'review-phone', 'review-method', 'review-address', 'review-registration',
        'review-Note', 'review-Invoice'
    ]) nodes[id] = node();
    for (const name of [
        'Method', 'City', 'Address', 'AddressDetails', 'PostalCode', 'OfficeCode', 'SubmissionToken', 'QuoteToken',
        '__RequestVerificationToken', 'TermsAccepted', 'Comment', 'InvoiceRequested', 'InvoiceDetails',
        'FirstName', 'LastName', 'Email', 'Phone', ...(guest ? ['CreateAccount', 'Password', 'ConfirmPassword'] : [])
    ]) fields[name] = Object.assign(node(), { name });
    if (guest) nodes['account-fields'] = node();
    fields.Method.value = '0';
    fields.Method.dataset = { label: 'Pickup', pickupAddress: 'Store' };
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
        document, window, URLSearchParams, AbortController,
        setTimeout(fn) { timers.add(fn); return fn; }, clearTimeout(fn) { timers.delete(fn); },
        fetch(url, options) { return new Promise(resolve => calls.push({ url, options, resolve })); }
    });
    const submit = nodes['checkout-submit'];
    return {
        fields, nodes, form, window, badge, saving, edit, track, calls, submit,
        next: nodes['checkout-review-button'], review: nodes['checkout-review'],
        post(submitter = submit) { return form.fire('submit', { submitter }); },
        change(target) { target.fire('change'); form.fire('change', { target }); },
        tick() { const pending = [...timers]; timers.clear(); pending.forEach(fn => fn()); },
        async respond(index, data, ok = true) {
            calls[index].resolve({ ok, json: async () => data });
            await new Promise(setImmediate);
        }
    };
}

function quote(token = 'quote') {
    return {
        token, goods: '30.00', delivery: '4.90', total: '34.90', itemCount: 2, beforeDiscount: '35.00', discount: '5.00',
        address: 'Resolved', google: true, paymentNotice: 'Deposit required',
        lines: [{ name: 'Chair', variant: 'Blue', image: '/chair.jpg', quantity: 2, price: '15.00', total: '30.00', availability: 'In stock' }]
    };
}

test('quote sends only delivery details and tokens, omitting contacts, passwords and disabled values', async () => {
    const ui = fixture();
    ui.fields.Password.value = 'secret';
    ui.fields.FirstName.value = 'private';
    for (const name of ['City', 'Address', 'PostalCode', 'OfficeCode']) {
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
        Method: '0', City: '', PostalCode: '', Address: '', OfficeCode: '',
        SubmissionToken: 'submission', __RequestVerificationToken: 'csrf'
    });
    await ui.respond(0, quote());
    assert.equal(ui.fields.QuoteToken.value, 'quote');
    assert.equal(ui.next.disabled, false);
    assert.equal(ui.submit.disabled, true);
});

test('server quote refreshes products, totals, discount, shipping, cart badge and payment notice', async () => {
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
    assert.equal(nodes['payment-note'].textContent, 'Deposit required');
    assert.equal(nodes['quote-google'].hidden, false);
    ui.form.fire('delivery-invalidated');
    assert.equal(nodes['quote-total'].textContent, '—');
    assert.equal(nodes['quote-address'].textContent, '');
    assert.equal(nodes['quote-google'].hidden, true);
    assert.equal(nodes['payment-note'].textContent, 'Default');
    ui.tick();
    await ui.respond(1, { ...quote(), discount: null, delivery: '0.00', freeDelivery: true, total: '30.00' });
    assert.equal(ui.saving.hidden, true);
    assert.equal(nodes['quote-delivery'].textContent, 'Free');
    assert.equal(nodes['quote-total'].textContent, '30.00 €');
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

test('office delivery waits for office, ignores hidden address and reviews the resolved office', async () => {
    const ui = fixture();
    const { Method, City, Address, OfficeCode } = ui.fields;
    Method.value = '2';
    Method.dataset = { label: 'Econt · Office', destination: 'office' };
    City.value = 'Plovdiv';
    Address.value = 'Previous street';
    Address.disabled = true;
    ui.change(Method);
    ui.tick();
    assert.equal(ui.calls.length, 0);
    OfficeCode.value = '42';
    ui.change(OfficeCode);
    ui.tick();
    assert.equal(ui.calls[0].options.body.get('OfficeCode'), '42');
    assert.equal(ui.calls[0].options.body.get('Address'), '');
    await ui.respond(0, quote());
    ui.next.fire('click');
    assert.equal(ui.nodes['review-method'].textContent, 'Econt · Office');
    assert.equal(ui.nodes['review-address'].textContent, 'Plovdiv · Resolved');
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
    ui.change(City);
    ui.tick();
    assert.equal(ui.calls.length, 0);
    Address.value = ' Street 7 ';
    ui.change(Address);
    ui.tick();
    assert.equal(ui.calls[0].options.body.get('OfficeCode'), '');
    assert.equal(ui.calls[0].options.body.get('Address'), 'Street 7');
    await ui.respond(0, quote());
    ui.next.fire('click');
    assert.equal(ui.nodes['review-address'].textContent, 'Plovdiv, 4000, Street 7, Floor 1');
});

test('own transport quotes from city but needs address for review', async () => {
    const ui = fixture();
    ui.fields.Method.value = '1';
    ui.fields.City.value = 'Plovdiv';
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
