const test = require('node:test');
const assert = require('node:assert/strict');
const vm = require('node:vm');
const fs = require('node:fs');
const path = require('node:path');
const source = fs.readFileSync(path.join(__dirname, '../../Algara.Web/wwwroot/js/checkout-delivery.js'), 'utf8');
const econt = ['2', '3', 'Econt'];
const speedy = ['4', '5', 'Speedy'];

function fixture(initial, carriers = [econt, speedy], own = false, staff = false, grant = null) {
    const node = (value = '', label = '') => ({
        value, dataset: { label }, handlers: {},
        addEventListener(event, handler) { this.handlers[event] = handler; }
    });
    function radioGroup(options) {
        const nodes = options.map(([value, name]) => node(value, name));
        let current = nodes[0];
        nodes.forEach(radio => Object.defineProperty(radio, 'checked', {
            get: () => current === radio,
            set: checked => { if (checked) current = radio; else if (current === radio) current = null; }
        }));
        return {
            querySelectorAll: () => nodes,
            choose(value) {
                current = nodes.find(r => r.value === value);
                current.handlers.change();
            },
            get selected() { return current?.value; }
        };
    }
    const modes = radioGroup([['0', 'Pickup'], ...(own || grant !== null ? [['1', 'Delivery']] : []),
        ...(carriers.length ? [['courier', 'Courier']] : [])]);
    const destinations = radioGroup([['office', 'To office'], ['address', 'To address']]);
    const method = node(String(initial));
    const city = node('Town');
    const code = node('00014');
    const fallback = grant === null ? null : node(grant);
    const ownRadio = modes.querySelectorAll().find(radio => radio.value === '1');
    const wrapper = node(), notice = node(), reset = node();
    if (fallback) ownRadio.disabled = !grant;
    city.form = node();
    city.form.querySelector = s => s === '[name$="SettlementCode"]' ? code : null;
    const office = node();
    const officeLabel = { dataset: { carrierLabel: '{0} office' } };
    const postal = node();
    const address = node();
    const extra = node();
    const courier = carriers.length ? node() : null;
    const provider = carriers.length ? node(carriers.length === 1 ? carriers[0][0] : '') : null;
    if (provider) {
        provider.options = carriers.map(([value, address, text]) => ({ value, dataset: { address }, textContent: text }));
        if (carriers.length > 1) provider.options.unshift({ value: '', dataset: {}, textContent: 'Choose carrier' });
        Object.defineProperty(provider, 'selectedOptions', { get: () => provider.options.filter(o => o.value === provider.value) });
        provider.choose = value => { provider.value = value; provider.handlers.change(); };
    }
    const unavailable = staff ? node() : null;
    const testNotice = node();
    const elements = {
        'econt-test-notice': testNotice,
        'delivery-fallback-token': fallback, 'delivery-own-choice': wrapper,
        'delivery-fallback-notice': notice, 'delivery-fallback-reset': reset,
        'delivery-unavailable': unavailable,
        'checkout-choices': modes, 'delivery-method': method, 'checkout-courier': courier, 'checkout-provider': provider,
        'checkout-destination-kind': courier && destinations, 'delivery-city': city, 'delivery-office': office,
        'delivery-office-label': officeLabel, PostalCode: postal, Address: address, AddressDetails: extra
    };
    const events = [];
    method.dispatchEvent = event => events.push([event.type, event.bubbles, method.value]);
    const window = node();
    vm.runInNewContext(source, {
        document: { getElementById: id => elements[id] }, window,
        Event: class { constructor(type, options) { this.type = type; this.bubbles = options.bubbles; } }
    });
    return { modes, destinations, provider, courier, method, city, office, officeLabel, address, postal, extra, events, window, unavailable, testNotice, code, fallback, ownRadio, wrapper, notice, reset };
}

for (const staff of [false, true]) {
    for (const [service, carrier] of [[2, econt], [3, econt], [4, speedy], [5, speedy]]) {
        test((staff ? 'staff' : 'customer') + ' must select own transport explicitly after courier failure ' + service, () => {
            const ui = fixture(service, [carrier], false, staff, '');
            assert.ok(ui.wrapper.hidden && ui.ownRadio.disabled && ui.notice.hidden && ui.reset.hidden);
            for (const invalid of ['', null, undefined, {}, true, '   ']) {
                ui.method.handlers['delivery:courier']({ detail: invalid });
                assert.ok(ui.wrapper.hidden && ui.ownRadio.disabled && ui.notice.hidden);
            }
            ui.method.handlers['delivery:courier']({ detail: 'signed-alternative' });
            assert.ok(!ui.wrapper.hidden && !ui.ownRadio.disabled && !ui.notice.hidden);
            assert.equal(ui.fallback.value, 'signed-alternative');
            assert.equal(ui.method.value, String(service));
            assert.equal(ui.modes.selected, 'courier');
            assert.deepEqual(ui.events, []);
            ui.modes.choose('1');
            assert.equal(ui.method.value, '1');
            assert.ok(ui.notice.hidden && ui.office.disabled && !ui.address.disabled && ui.address.required);
            assert.equal(ui.city.value, 'Town');
            assert.equal(ui.code.value, '00014');
            assert.equal(ui.fallback.disabled, false);
            assert.deepEqual(ui.events, [['change', true, '1']]);
            ui.method.handlers['delivery:courier']({ detail: 'stale' });
            assert.equal(ui.fallback.value, 'signed-alternative');
            ui.modes.choose('0');
            assert.ok(ui.fallback.disabled && ui.wrapper.hidden && ui.notice.hidden);
            assert.equal(ui.fallback.value, '');
            ui.modes.choose('courier');
            ui.method.handlers['delivery:courier']({});
            assert.ok(ui.wrapper.hidden && ui.ownRadio.disabled && ui.notice.hidden);
            assert.equal(ui.fallback.value, '');
        });
    }
}

for (const change of ['typing', 'settlement', 'quantity', 'add', 'remove']) {
    test('a restored alternative is revoked after ' + change + ', without defaulting to pickup', () => {
        const ui = fixture(1, [econt], false, true, 'accepted');
        assert.equal(ui.method.value, '1');
        assert.ok(!ui.ownRadio.disabled && !ui.wrapper.hidden && ui.notice.hidden);
        ui.city.form.handlers.input({ target: ui.address });
        ui.city.form.handlers.input({ target: ui.code });
        assert.equal(ui.fallback.value, 'accepted');
        if (change === 'typing') ui.city.form.handlers.input({ target: ui.city });
        if (change === 'settlement') {
            ui.code.value = '00028';
            ui.city.form.handlers.input({ target: ui.code });
        }
        if (change === 'quantity') ui.city.form.handlers.input({ target: { name: 'Lines[0].Quantity' } });
        if (change === 'add' || change === 'remove') ui.city.form.handlers.submit({ submitter: { value: change + ':3' } });
        assert.equal(ui.method.value, '');
        assert.equal(ui.modes.selected, undefined);
        assert.equal(ui.fallback.value, '');
        assert.ok(ui.wrapper.hidden && ui.ownRadio.disabled && ui.notice.hidden && !ui.reset.hidden);
        assert.ok(!ui.city.disabled && ui.address.disabled && ui.office.disabled);
        ui.modes.choose('courier');
        assert.equal(ui.method.value, '2');
        assert.ok(ui.reset.hidden && !ui.office.disabled);
    });
}

test('expired alternative on validation return cannot silently turn into pickup', () => {
    const ui = fixture(1, [econt], false, false, '');
    assert.equal(ui.method.value, '');
    assert.equal(ui.modes.selected, undefined);
    assert.ok(ui.wrapper.hidden && ui.ownRadio.disabled && !ui.reset.hidden && !ui.city.disabled);
});

test('retyping during a courier retry revokes only the extra option', () => {
    const ui = fixture(3, [econt], false, false, 'accepted');
    assert.ok(!ui.notice.hidden);
    ui.city.form.handlers.input({ target: ui.city });
    assert.ok(ui.wrapper.hidden && ui.ownRadio.disabled && ui.notice.hidden && ui.reset.hidden);
    assert.equal(ui.method.value, '3');
    assert.equal(ui.fallback.value, '');
    assert.deepEqual(ui.events, []);
});

for (const action of ['provider', 'address-kind', 'office-kind', 'address', 'postal', 'office', 'staff-retry']) {
    test('only the current rejected courier quote can offer a backup after ' + action, () => {
        const initial = ['office', 'address-kind'].includes(action) ? 2 : 3;
        const ui = fixture(initial, [econt, speedy], false, true, 'refusal');
        assert.ok(!ui.wrapper.hidden && !ui.notice.hidden);
        assert.ok(ui.fallback.disabled, 'Courier submissions never include the grant');
        if (action === 'provider') ui.provider.choose('4');
        if (action === 'address-kind') ui.destinations.choose('address');
        if (action === 'office-kind') ui.destinations.choose('office');
        if (action === 'staff-retry') ui.city.form.handlers.submit({submitter: { value: 'preview' }});
        if (['address', 'postal', 'office'].includes(action)) {
            const field = ui[action];
            field.value = 'new';
            ui.city.form.handlers.input({target: field, type: 'input'});
        }
        assert.ok(ui.wrapper.hidden && ui.notice.hidden && ui.ownRadio.disabled);
        assert.equal(ui.fallback.value, '');
        assert.equal(ui.modes.selected, 'courier');
    });
}

test('address blur after a refusal keeps the offer available until the direct switch to own transport', () => {
    const ui = fixture(3, [econt], false, false, '');
    ui.address.value = 'Street 3';
    ui.method.handlers['delivery:courier']({detail: 'new'});
    ui.city.form.handlers.change({target: ui.address, type: 'change'});
    assert.equal(ui.fallback.value, 'new');
    ui.modes.choose('1');
    ui.address.value = 'Street 5';
    ui.city.form.handlers.input({target: ui.address, type: 'input'});
    ui.city.form.handlers.submit({submitter: {value:'preview'}});
    assert.equal(ui.fallback.value, 'new');
    assert.ok(!ui.fallback.disabled);
    ui.modes.choose('courier');
    assert.equal(ui.fallback.value, '');
    assert.ok(ui.wrapper.hidden);
});

test('when sandbox is configured, its warning is visible only for Econt', () => {
    const ui = fixture(0);
    assert.equal(ui.testNotice.hidden, true);
    ui.modes.choose('courier');
    assert.equal(ui.testNotice.hidden, true);
    ui.provider.choose('2');
    assert.equal(ui.testNotice.hidden, false);
    ui.destinations.choose('address');
    assert.equal(ui.testNotice.hidden, false);
    ui.provider.choose('4');
    assert.equal(ui.testNotice.hidden, true);
    ui.provider.choose('2');
    ui.modes.choose('0');
    assert.equal(ui.testNotice.hidden, true);
    assert.equal(fixture(2, [econt]).testNotice.hidden, false);
});

for (const initial of [0, 1, 2, 3, 4, 5]) {
    test('restores allowed checkout method ' + initial + ' after validation', () => {
        const ui = fixture(initial, initial === 1 ? [] : [econt, speedy], initial === 1);
        assert.equal(ui.method.value, String(initial));
        assert.equal(ui.modes.selected, initial >= 2 ? 'courier' : String(initial));
        if (initial >= 2) {
            assert.equal(ui.provider.value, initial >= 4 ? '4' : '2');
            assert.equal(ui.destinations.selected, initial % 2 ? 'address' : 'office');
        }
        assert.equal(ui.events.length, 0);
    });
}

for (const [office, address, name] of [econt, speedy]) {
    test(name + ' as only provider selects office automatically and changes one shared destination', () => {
        const ui = fixture(0, [[office, address, name]]);
        assert.ok(ui.courier.hidden && ui.provider.disabled && ui.destinations.disabled);
        ui.modes.choose('courier');
        assert.equal(ui.courier.hidden, false);
        assert.equal(ui.provider.disabled, false);
        assert.equal(ui.destinations.disabled, false);
        assert.equal(ui.method.value, office);
        assert.equal(ui.officeLabel.textContent, name + ' office');
        assert.equal(ui.method.dataset.label, name + ' · To office');
        assert.ok(ui.city.required && ui.office.required && ui.address.disabled && ui.extra.disabled && ui.postal.disabled);
        ui.destinations.choose('address');
        assert.equal(ui.method.value, address);
        assert.equal(ui.method.dataset.label, name + ' · To address');
        assert.equal(ui.provider.value, office);
        assert.ok(ui.city.required && ui.office.disabled && ui.address.required && !ui.extra.disabled && !ui.postal.disabled);
        ui.modes.choose('0');
        assert.equal(ui.method.value, '0');
        assert.equal(ui.method.dataset.label, 'Pickup');
        assert.ok(ui.courier.hidden && ui.city.disabled && ui.office.disabled && ui.address.disabled);
        assert.deepEqual(ui.events, [['change', true, office], ['change', true, address], ['change', true, '0']]);
    });
}

test('multiple carriers require a provider before quoting and retain the locally selected city', () => {
    const ui = fixture(0);
    ui.modes.choose('courier');
    assert.equal(ui.method.value, '');
    assert.equal(ui.method.dataset.destination, '');
    assert.ok(ui.city.disabled && ui.office.disabled && ui.address.disabled);
    ui.provider.choose('2');
    assert.equal(ui.method.value, '2');
    assert.equal(ui.city.value, 'Town');
    ui.city.value = 'Varna';
    ui.destinations.choose('address');
    assert.equal(ui.city.value, 'Varna');
    ui.provider.choose('4');
    assert.equal(ui.method.value, '5');
    assert.equal(ui.method.dataset.label, 'Speedy · To address');
    assert.equal(ui.city.value, 'Varna');
    ui.provider.choose('');
    assert.deepEqual(ui.events.at(-1), ['change', true, '']);
});

test('disabled carrier restored after failed submit falls back to pickup', () => {
    const ui = fixture(5, [econt]);
    assert.equal(ui.method.value, '0');
    assert.equal(ui.modes.selected, '0');
    assert.ok(ui.provider.disabled && ui.city.disabled && ui.office.disabled);
});

test('staff must choose again when a cart edit removes their courier, even after another postback', () => {
    for (const previous of ['2', '']) {
        const ui = fixture(previous, [], false, true);
        assert.equal(ui.modes.selected, undefined);
        assert.equal(ui.method.value, '');
        assert.equal(ui.unavailable.hidden, false);
        assert.ok(ui.city.disabled && ui.office.disabled && ui.address.disabled);
        ui.window.handlers.pageshow();
        assert.equal(ui.method.value, '');
        ui.modes.choose('0');
        assert.equal(ui.unavailable.hidden, true);
        assert.equal(ui.method.value, '0');
        assert.deepEqual(ui.events.at(-1), ['change', true, '0']);
    }
});

test('staff can choose the remaining carrier but it cannot silently replace an unavailable one', () => {
    const ui = fixture(2, [speedy], false, true);
    assert.equal(ui.method.value, '');
    assert.equal(ui.courier.hidden, true);
    ui.modes.choose('courier');
    assert.equal(ui.method.value, '4');
    assert.equal(ui.unavailable.hidden, true);
    assert.equal(ui.office.disabled, false);
});

test('without carriers pickup and own transport are still functional', () => {
    const ui = fixture(0, [], true);
    ui.modes.choose('1');
    assert.equal(ui.method.value, '1');
    assert.equal(ui.method.dataset.label, 'Delivery');
    assert.ok(ui.city.required && ui.address.required && ui.office.disabled && !ui.extra.disabled);
    ui.modes.choose('0');
    assert.ok(ui.city.disabled && ui.address.disabled && ui.postal.disabled && ui.extra.disabled);
});

test('page restore synchronizes the method with the visible controls', () => {
    const ui = fixture(2);
    ui.provider.value = '4';
    ui.window.handlers.pageshow();
    assert.equal(ui.method.value, '4');
    assert.deepEqual(ui.events.at(-1), ['change', true, '4']);
});

test('a checkout without a valid cart does not register delivery controls', () => {
    assert.doesNotThrow(() => vm.runInNewContext(source, { document: { getElementById: () => null } }));
});
