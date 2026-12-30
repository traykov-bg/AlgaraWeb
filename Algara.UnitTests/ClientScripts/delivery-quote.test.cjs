const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
const source = fs.readFileSync(path.join(__dirname, '../../Algara.Web/wwwroot/js/delivery-quote.js'), 'utf8');

const flush = () => new Promise(resolve => setImmediate(resolve));
const ok = data => ({ ok: true, json: async () => data });
const first = { code: '01234', type: 'с.', name: 'Баня', municipality: 'Карлово', region: 'Пловдив' };
const second = { ...first, code: '22334', municipality: 'Несебър', region: 'Бургас' };
const third = { code: '56784', type: 'гр.', name: 'Пловдив', municipality: 'Пловдив', region: 'Пловдив' };
const offices = { offices: [{ code: '8', name: 'Central', address: 'Street 1' }] };

function node(value = '') {
    return {
        value, dataset: {}, attributes: {}, handlers: {}, children: [], selectors: {},
        addEventListener(event, fn) { (this.handlers[event] ??= []).push(fn); },
        fire(event, extra) {
            const e = { target: this, preventDefault() { this.defaultPrevented = true; }, ...extra };
            for (const fn of this.handlers[event] || []) fn(e);
            return e;
        },
        dispatchEvent(event) {
            this.fire(event.type);
            if (event.bubbles) this.form.fire(event.type, { target: this });
        },
        querySelector(key) { return this.selectors[key] || null; },
        hasAttribute(key) { return Object.hasOwn(this.attributes, key); },
        setAttribute(key, value) { this.attributes[key] = value; },
        removeAttribute(key) { delete this.attributes[key]; },
        setCustomValidity(text) { this.error = text; },
        replaceChildren(...items) { this.children = items; },
        append(...items) { this.children.push(...items); },
        scrollIntoView() { this.scrolled = true; },
        focus() { this.fire('focus'); },
        contains(target) { return this === target || Object.values(this.selectors).includes(target); }
    };
}

function fixture(initial = '1', { staff, admin, selected, savedOffice, preview, lines = [], response, lookup, grant } = {}) {
    const timers = new Set(), calls = [], searches = [], selections = [];
    const form = node(), method = node(initial), city = node(selected?.name), code = node(selected?.code);
    const fallback = grant === undefined ? null : node(grant);
    const notice = node();
    if (fallback) method.dispatchEvent = event => {
        if (event.type === 'delivery:courier') fallback.value = event.detail || '';
    };
    const office = node(preview ? '7' : ''), toggle = node(), picker = node(), popup = node();
    const status = node(), list = node(), empty = node(), officeStatus = node(), retry = node();
    const destination = node(), officeBlock = node(), address = node();
    code.form = city.form = form;
    city.id = 'delivery-city';
    office.dataset = { savedOffice, empty: 'Choose office' };
    office.options = preview ? ['', '7'] : [''];
    office.remove = i => office.options.splice(i, 1);
    office.appendChild = option => office.options.push(option);
    office.replaceChildren = (...options) => { office.value = ''; office.options = options; };
    status.dataset = { select: 'Choose city', loading: 'Loading', error: 'Failed', area: 'общ. {0}, обл. {1}' };
    officeStatus.dataset = {
        loading: 'Loading offices', error: 'Lookup failed', select: 'Choose office',
        errors: JSON.stringify({ NoOffices: 'No offices', OfficeLookupUnavailable: 'Unavailable' })
    };
    form.dataset.officesUrl = staff ? '/Checkout/Staff/Offices' : '/Shipping/Offices';
    if (staff) form.setAttribute('data-store-staff', '');
    form.selectors = {
        '#delivery-fallback-token': fallback,
        '#delivery-method': method, '#delivery-office': office, '#delivery-office-status': officeStatus,
        '#delivery-office-retry': retry, '[data-delivery-destination]': destination,
        '[data-delivery-office]': officeBlock, 'input[name="__RequestVerificationToken"]': node('token')
    };
    form.querySelectorAll = selector => selector === 'input[name^="Lines["]' ? lines : [address];
    form.addEventListener('input', event => { if (event.target === code) selections.push(code.value); });
    function setMethod(value) {
        method.value = value;
        method.dataset.destination = ['2', '4'].includes(value) ? 'office' : 'address';
        method.fire('change');
    }
    setMethod(initial);
    const block = node();
    block.selectors = { '[data-method]': method, '[data-office]': office,
        '[data-transport-fallback]': fallback, '[data-fallback-notice]': notice };
    picker.closest = selector => admin && selector === '[data-destination]' ? block : null;
    picker.dataset.settlementsUrl = '/Shipping/Settlements';
    picker.selectors = {
        '[role="combobox"]': city, 'input[type="hidden"]': code, button: admin ? null : toggle,
        '.delivery-city-popup': popup
    };
    picker.parentElement = node();
    picker.parentElement.selectors['.delivery-city-status'] = status;
    popup.selectors = { '[role="listbox"]': list, p: empty };
    const document = node();
    document.createElement = () => node();
    const scope = { querySelectorAll: selector => selector === '[data-settlements-url]' ? [picker] : [] };
    document.querySelectorAll = admin ? () => [] : scope.querySelectorAll;
    vm.runInNewContext(source, {
        CustomEvent: class { constructor(type, data) { this.type = type; this.detail = data.detail; } },
        document, Event, URLSearchParams, Option: function(text, value) { this.text = text; this.value = value; },
        setTimeout(fn) { timers.add(fn); return fn; }, clearTimeout(fn) { timers.delete(fn); },
        async fetch(url, options) {
            if (url === form.dataset.officesUrl) {
                calls.push({ url, options });
                return response ? response(options) : ok(offices);
            }
            searches.push({ url, options });
            return lookup ? lookup(url) : ok([first, second, third]);
        }
    });
    if (admin) document.fire('admin:editor', { detail: { root: scope } });

    return {
        form, method, city, code, office, fallback, notice, block, list, status, officeStatus, retry, picker, popup, toggle, empty,
        destination, officeBlock, address, calls, searches, selections, setMethod,
        async open() { city.fire('focus'); await flush(); },
        type(term) { city.value = term; city.fire('input'); },
        async tick() { const pending = [...timers]; timers.clear(); pending.forEach(fn => fn()); await flush(); },
        async select(index = 0) { list.children[index].fire('click'); await flush(); }
    };
}

test('empty cart and other pages without a selector do not need a form or issue requests', () => {
    vm.runInNewContext(source, { document: { querySelectorAll: () => [], addEventListener() {} } });
});

for (const value of ['0', '']) {
    test('pickup and unselected courier hide destination and do not post old selections: ' + value, async () => {
        const ui = fixture(value, { selected: first });
        assert.ok(ui.city.disabled && ui.code.disabled && !ui.city.required);
        assert.ok(ui.destination.hidden && ui.officeBlock.hidden && ui.address.hidden);
        await ui.open();
        assert.equal(ui.searches.length + ui.calls.length, 0);
        assert.equal(ui.city.error, '');
    });
}

for (const method of ['1', '2', '3', '4', '5']) {
    test('method ' + method + ' searches the local directory only, with an explicit choice even for a full name', async () => {
        const ui = fixture(method);
        const office = ['2', '4'].includes(method);
        assert.ok(!ui.city.disabled && !ui.code.disabled && ui.city.required);
        assert.equal(ui.destination.hidden, false);
        assert.equal(ui.officeBlock.hidden, !office);
        assert.equal(ui.address.hidden, office);
        assert.equal(ui.searches.length, 0);
        ui.type('Б');
        ui.type('Баня');
        await ui.tick();
        assert.equal(ui.searches.length, 1);
        const query = ui.searches[0];
        assert.equal(query.url, '/Shipping/Settlements?term=' + encodeURIComponent('Баня'));
        assert.equal(query.options.method, 'GET');
        assert.equal(query.options.body, undefined);
        assert.equal(ui.code.value, '');
        assert.equal(ui.city.error, 'Choose city');
        assert.equal(ui.calls.length, 0);
        assert.equal(ui.list.children[0].children[0].textContent, 'с. Баня');
        assert.equal(ui.list.children[0].children[1].textContent, 'общ. Карлово, обл. Пловдив');
        assert.equal(ui.list.children[1].children[1].textContent, 'общ. Несебър, обл. Бургас');
        await ui.select();
        assert.equal(ui.city.value, 'Баня');
        assert.equal(ui.code.value, '01234');
        assert.equal(ui.city.error, '');
        assert.equal(ui.status.textContent, '');
        assert.deepEqual(ui.selections, ['01234']);
        assert.equal(ui.popup.hidden, true);
        assert.equal(ui.calls.length, Number(office));
        if (office) {
            assert.equal(ui.calls[0].url, '/Shipping/Offices');
            assert.equal(ui.calls[0].options.method, 'POST');
            assert.deepEqual(Object.fromEntries(ui.calls[0].options.body), {
                __RequestVerificationToken: 'token', method, city: 'Баня', settlementCode: '01234', json: 'true'
            });
            assert.equal(ui.office.options[1].textContent, 'Central — Street 1');
            assert.equal(ui.officeStatus.textContent, 'Choose office');
            ui.office.value = '8';
            ui.office.fire('change');
            assert.equal(ui.office.error, '');
        }
        ui.type('Баня');
        assert.equal(ui.code.value, '');
        assert.equal(ui.office.value, '');
        assert.equal(ui.office.options.length, 1);
        assert.equal(ui.city.error, 'Choose city');
    });
}

test('a late click on a stale suggestion cannot accept the wrong city', async () => {
    const ui = fixture('2');
    await ui.open();
    const previous = ui.list.children[0];
    ui.type('Пловдив');
    previous.fire('click');
    assert.equal(ui.code.value, '');
    assert.equal(ui.calls.length, 0);
});

test('selecting the same name in another municipality changes identity and invalidates the signed preview', async () => {
    const ui = fixture('1', { selected: first });
    assert.equal(ui.city.value, first.name);
    assert.equal(ui.status.textContent, '');
    assert.equal(ui.city.error, '');
    await ui.open();
    assert.equal(ui.searches[0].url, '/Shipping/Settlements?term=' + encodeURIComponent(first.name));
    await ui.select(1);
    assert.equal(ui.city.value, first.name);
    assert.equal(ui.status.textContent, '');
    assert.equal(ui.code.value, second.code);
    assert.deepEqual(ui.selections, [second.code]);
});

test('keyboard navigation selects the highlighted city, Escape and Tab close the list', async () => {
    const ui = fixture();
    const key = key => ui.city.fire('keydown', { key });
    ui.toggle.fire('click');
    await flush();
    assert.equal(ui.city.attributes['aria-expanded'], 'true');
    assert.equal(ui.toggle.attributes['aria-expanded'], 'true');
    assert.equal(key('Enter').defaultPrevented, true);
    assert.equal(ui.code.value, '');
    assert.equal(key('ArrowUp').defaultPrevented, true);
    assert.equal(ui.list.children[2].attributes['aria-selected'], 'true');
    key('ArrowDown');
    assert.equal(ui.city.attributes['aria-activedescendant'], ui.list.children[0].id);
    assert.equal(ui.list.children[0].scrolled, true);
    key('ArrowDown');
    assert.equal(key('Enter').defaultPrevented, true);
    assert.equal(ui.code.value, second.code);
    assert.equal(ui.city.value, second.name);
    assert.ok(ui.popup.hidden);
    assert.equal(ui.city.attributes['aria-activedescendant'], undefined);
    for (const action of ['Escape', 'Tab']) {
        await ui.open();
        key(action);
        assert.equal(ui.toggle.attributes['aria-expanded'], 'false');
        assert.equal(ui.city.attributes['aria-expanded'], 'false');
        assert.equal(ui.code.value, second.code);
    }
});

test('a single match still requires a user action, then Enter commits it', async () => {
    const ui = fixture('1', { lookup: () => ok([third]) });
    ui.type('plovdiv');
    await ui.tick();
    assert.equal(ui.code.value, '');
    ui.city.fire('keydown', { key: 'Enter' });
    assert.equal(ui.code.value, third.code);
    assert.equal(ui.city.value, 'Пловдив');
});

test('no matches shows an empty state and Enter cannot submit an arbitrary city', async () => {
    const ui = fixture('2', { lookup: () => ok([]) });
    await ui.open();
    assert.ok(!ui.empty.hidden && !ui.popup.hidden);
    assert.equal(ui.city.fire('keydown', { key: 'Enter' }).defaultPrevented, true);
    assert.equal(ui.calls.length, 0);
    assert.equal(ui.city.error, 'Choose city');
});

for (const failure of [{ ok: false }, ok(['City']), ok([{ ...first, code: 1234 }]), ok(null)]) {
    test('a failed or malformed directory response cannot create a selection, retry stays local', async () => {
        let attempt = 0;
        const ui = fixture('2', { lookup: () => attempt++ ? ok([third]) : failure });
        await ui.open();
        assert.equal(ui.status.textContent, 'Failed');
        assert.equal(ui.city.error, 'Choose city');
        assert.equal(ui.code.value, '');
        assert.equal(ui.popup.hidden, true);
        ui.city.fire('click');
        await flush();
        assert.equal(ui.list.children.length, 1);
        assert.equal(ui.calls.length, 0);
    });
}

for (const change of ['typing', 'switch', 'escape', 'blur']) {
    test('late directory response cannot reopen or replace current list after ' + change, async () => {
        let finish;
        const ui = fixture('2', { lookup: () => finish ? ok([third]) : new Promise(resolve => { finish = resolve; }) });
        await ui.open();
        if (change === 'typing') { ui.type('Пловдив'); await ui.tick(); }
        if (change === 'switch') ui.setMethod('3');
        if (change === 'escape') ui.city.fire('keydown', { key: 'Escape' });
        if (change === 'blur') ui.picker.fire('focusout', { relatedTarget: null });
        finish(ok([first, second]));
        await flush();
        assert.equal(ui.list.children.length, change === 'typing' ? 1 : 0);
        assert.equal(ui.popup.hidden, change !== 'typing');
        assert.equal(ui.code.value, '');
        assert.equal(ui.city.attributes['aria-busy'], undefined);
        assert.equal(ui.calls.length, 0);
    });
}

for (const change of ['typing', 'carrier', 'other-city', 'pickup', 'address']) {
    test('late office response is discarded after ' + change, async () => {
        let finish;
        const ui = fixture('2', { response: () => finish ? ok(offices) : new Promise(resolve => { finish = resolve; }) });
        await ui.open();
        await ui.select();
        if (change === 'carrier') ui.setMethod('4');
        if (change === 'typing') ui.type('Other');
        if (change === 'other-city') { await ui.open(); await ui.select(1); }
        if (change === 'pickup') ui.setMethod('0');
        if (change === 'address') ui.setMethod('3');
        finish(ok({ offices: [{ code: '9', name: 'Stale', address: 'Old' }] }));
        await flush();
        const latest = change === 'carrier' || change === 'other-city';
        assert.equal(ui.office.options.length, latest ? 2 : 1);
        if (latest) assert.equal(ui.office.options[1].value, '8');
        assert.equal(ui.office.attributes['aria-busy'], undefined);
        if (change === 'other-city') assert.equal(ui.calls[1].options.body.get('settlementCode'), second.code);
        if (change === 'carrier') assert.equal(ui.calls[1].options.body.get('method'), '4');
    });
}

for (const [mode, response, message] of [
    ['http error', { ok: false }, 'Lookup failed'],
    ['invalid data', ok({ offices: [{}] }), 'Lookup failed'],
    ['empty result', ok({ offices: [] }), 'No offices'],
    ['carrier rejection', ok({ errorKey: 'OfficeLookupUnavailable' }), 'Unavailable'],
    ['unknown office failure', ok({ errorKey: '<private>' }), 'Lookup failed']
]) {
    test('office lookup displays safe inline feedback for ' + mode, async () => {
        const ui = fixture('2', { response: () => response });
        await ui.open();
        await ui.select();
        assert.equal(ui.office.options.length, 1);
        assert.equal(ui.officeStatus.textContent, message);
        assert.equal(ui.office.error, 'Choose office');
    });
}

for (const staff of [false, true]) {
    for (const errorKey of ['OfficeLookupUnavailable', null]) {
        test((staff ? 'staff' : 'customer') + ' office lookup never offers transport after ' + (errorKey || 'empty list'), async () => {
            let count = 0;
            const ui = fixture('2', { selected: first, grant: 'prior', staff,
                response: () => count++ ? ok(offices) : ok({ offices: [], errorKey }) });
            assert.equal(ui.fallback.value, '');
            await flush();
            assert.equal(ui.calls[0].options.body.has('TransportFallbackToken'), false);
            assert.equal(ui.fallback.value, '');
            assert.equal(ui.method.value, '2');
            assert.equal(ui.officeStatus.textContent, errorKey ? 'Unavailable' : 'No offices');
            assert.equal(ui.code.value, first.code);
            assert.ok(!ui.retry.hidden && !ui.retry.disabled);
            ui.retry.fire('click');
            if (staff) {
                assert.equal(ui.calls.length, 1, 'Staff retry uses the dedicated form command');
            } else {
                assert.ok(ui.retry.hidden && ui.retry.disabled);
                await flush();
                assert.equal(ui.calls.length, 2);
                assert.equal(ui.calls[1].options.body.get('settlementCode'), first.code);
                assert.equal(ui.office.options[1].value, '8');
                assert.ok(ui.retry.hidden && ui.retry.disabled);
                assert.equal(ui.fallback.value, '');
            }
        });
    }
}
for (const action of ['quantity', 'method', 'city']) {
    test('late office failure after changing ' + action + ' cannot authorize fallback', async () => {
        let finish;
        const ui = fixture('2', { staff: true, selected: first, grant: '',
            response: () => new Promise(resolve => { finish = resolve; }) });
        await flush();
        if (action === 'quantity') ui.form.fire('input', { target: { name: 'Lines[0].Quantity' } });
        if (action === 'method') ui.setMethod('3');
        if (action === 'city') ui.type('Other');
        finish(ok({ offices: [], errorKey: 'OfficeLookupUnavailable' }));
        await flush();
        assert.equal(ui.fallback.value, '');
        assert.equal(ui.officeStatus.textContent, '');
        if (action === 'quantity') assert.equal(ui.retry.disabled, false);
    });
}

test('reselection after a revoked alternative keeps the picker editable but hides the old destination', async () => {
    const ui = fixture('1', { selected: third, grant: 'initial' });
    ui.method.dataset.pendingSettlement = 'true';
    ui.setMethod('');
    assert.ok(!ui.city.disabled && !ui.code.disabled && !ui.destination.hidden);
    assert.ok(ui.officeBlock.hidden && ui.address.hidden);
    await ui.open();
    await ui.select(0);
    assert.equal(ui.code.value, first.code);
    assert.equal(ui.calls.length, 0);
});

test('admin direct switch to own transport alone preserves the grant', () => {
    const ui = fixture('4', { admin: true, selected: first, grant: 'signed' });
    ui.setMethod('1');
    assert.equal(ui.fallback.value, 'signed');
    assert.equal(ui.fallback.disabled, false);
    assert.equal(ui.notice.hidden, true);
    ui.block.fire('input', {target: {name: 'Destination.Address'}});
    ui.form.fire('submit');
    assert.equal(ui.fallback.value, 'signed');
    ui.setMethod('4');
    assert.equal(ui.fallback.value, '');
    assert.equal(ui.notice.hidden, true);
});

for (const change of ['city', 'duplicate', 'line', 'split', 'method', 'address', 'postal', 'office', 'retry']) {
    test('admin prefilled fallback is invalidated on ' + change, async () => {
        const ui = fixture('4', { admin: true, selected: first, grant: 'signed' });
        assert.equal(ui.notice.hidden, false);
        assert.equal(ui.fallback.disabled, true);
        if (change === 'method') ui.setMethod('3');
        if (change === 'address') ui.block.fire('input', { target: { name: 'Destination.Address' } });
        if (change === 'postal') ui.block.fire('input', { target: { name: 'Separated.PostalCode' } });
        if (change === 'office') ui.block.fire('change', { target: ui.office });
        if (change === 'retry') ui.form.fire('submit');
        if (change === 'city') ui.type('New');
        if (change === 'duplicate') { await ui.open(); await ui.select(1); }
        if (change === 'line') ui.form.fire('input', { target: { name: 'Lines[3].Quantity' } });
        if (change === 'split') ui.form.fire('input', { target: { name: 'Quantities[42]' } });
        assert.equal(ui.fallback.value, '');
        assert.equal(ui.notice.hidden, true);
    });
}

test('changing from address to office retains only the selected city and loads its offices', async () => {
    const ui = fixture('3', { selected: third });
    ui.setMethod('2');
    await flush();
    assert.equal(ui.calls[0].options.body.get('city'), third.name);
    assert.equal(ui.calls[0].options.body.get('settlementCode'), third.code);
    assert.equal(ui.office.value, '');
    assert.equal(ui.office.options[1].value, '8');
    assert.equal(ui.searches.length, 0);
    ui.setMethod('');
    assert.ok(ui.destination.hidden && ui.city.disabled && ui.code.disabled);
    assert.equal(ui.office.options.length, 1);
});

test('staff lookup sends only line identities, quantities, method, selected city, code and CSRF', async () => {
    const lines = [
        { name: 'Lines[0].ProductN', value: '81' }, { name: 'Lines[0].Quantity', value: '2' },
        { name: 'Lines[1].ProductN', value: '82' }, { name: 'Lines[1].VariantN', value: '9' },
        { name: 'Lines[1].Quantity', value: '5' }, { name: 'Lines[0].Price', value: '111' },
        { name: 'ContactName', value: 'Private' }, { name: 'Destination.Address', value: 'Hidden' }
    ];
    const ui = fixture('4', { staff: true, lines });
    await ui.open();
    await ui.select();
    assert.equal(ui.searches[0].url, '/Shipping/Settlements?term=');
    assert.equal(ui.searches[0].options.body, undefined);
    assert.equal(ui.calls[0].url, '/Checkout/Staff/Offices');
    assert.deepEqual(Object.fromEntries(ui.calls[0].options.body), {
        __RequestVerificationToken: 'token', method: '4', city: first.name, settlementCode: first.code, json: 'true',
        'Lines[0].ProductN': '81', 'Lines[0].Quantity': '2', 'Lines[1].ProductN': '82',
        'Lines[1].VariantN': '9', 'Lines[1].Quantity': '5'
    });
    assert.deepEqual(ui.selections, [first.code]);
});

for (const savedOffice of ['7', '8']) {
    test('staff restores office ' + savedOffice + ' only when present and never carries over to another town', async () => {
        const ui = fixture('2', { staff: true, selected: first, savedOffice });
        await flush();
        assert.equal(ui.office.value, savedOffice === '8' ? '8' : '');
        assert.equal(ui.officeStatus.textContent, savedOffice === '8' ? '' : 'Choose office');
        await ui.open();
        await ui.select(2);
        assert.equal(ui.office.value, '');
        assert.equal(ui.office.error, 'Choose office');
    });
}

test('staff preview keeps server-verified offices with no network traffic', () => {
    const ui = fixture('2', { staff: true, selected: first, preview: true });
    assert.equal(ui.calls.length + ui.searches.length, 0);
    assert.equal(ui.office.value, '7');
    assert.equal(ui.city.error, '');
    assert.equal(ui.status.textContent, '');
    ui.type('Other');
    assert.equal(ui.office.value, '');
    assert.equal(ui.code.value, '');
});

test('staff office failure offers the manual offices command only while still relevant', async () => {
    const ui = fixture('2', { staff: true, selected: first, response: () => ({ ok: false }) });
    await flush();
    assert.ok(!ui.retry.hidden && !ui.retry.disabled);
    ui.setMethod('3');
    assert.ok(ui.retry.hidden && ui.retry.disabled);
});

test('admin editor selections stay independent across split destinations and retain the manual office command', async () => {
    const left = fixture('1', { admin: true, selected: first });
    const right = fixture('4', { admin: true, selected: third, preview: true });
    assert.equal(left.code.value, first.code);
    assert.equal(right.office.value, '7');
    await left.open();
    await left.select(1);
    assert.equal(left.code.value, second.code);
    assert.equal(right.code.value, third.code);
    assert.equal(right.office.value, '7');
    right.type('Баня');
    assert.equal(right.office.value, '');
    await right.tick();
    await right.select(0);
    assert.equal(right.code.value, first.code);
    assert.equal(right.calls.length, 0);
    assert.deepEqual(right.selections, [first.code]);
    assert.deepEqual(left.selections, [second.code]);
});

test('admin switching to pickup removes settlement validation and excludes old codes from submission', () => {
    const ui = fixture('1', { admin: true });
    assert.equal(ui.city.error, 'Choose city');
    ui.setMethod('0');
    assert.equal(ui.city.error, '');
    assert.ok(ui.code.disabled && ui.city.disabled);
});
