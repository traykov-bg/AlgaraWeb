const test = require('node:test');
const assert = require('node:assert/strict');
const { readFileSync } = require('node:fs');
const { runInNewContext } = require('node:vm');
const script = require.resolve('../../Algara.Web/wwwroot/js/admin-external-advance.js');
const { breakdown, saleTotals } = require(script);

test('external advance basis uses the full gross amount and assigns the residual cents to VAT', () => {
    assert.deepEqual(breakdown('360,00'), { amount: 36000, net: 30000, vat: 6000 });
    assert.deepEqual(breakdown('0.03'), { amount: 3, net: 3, vat: 0 });
    assert.deepEqual(breakdown('1.5'), { amount: 150, net: 125, vat: 25 });
    for (const bad of ['', '.01', '-1', '120,555', '10e2', '1.000,00']) assert.equal(breakdown(bad), null);
});

function open(fetch, sale, note) {
    function control(value = '') {
        const label = {};
        return { value, files: [], label, closest: () => label, focus() {}, classList: { add() {}, toggle() {} },
            setAttribute(key, value) { this[key] = value; }, removeAttribute(key) { delete this[key]; },
            addEventListener(event, callback) { this[event] = callback; }, setCustomValidity(value) { this.error = value; } };
    }
    const fields = {
        number: control(), amount: control('125,50'), confirmed: control(), original: control(),
        invoiceDate: { ...control(), min: '2026-03-01', max: '2026-03-17' }
    };
    Object.defineProperty(fields.original, 'value', { set(value) { if (value === '') this.files = []; } });
    const ui = { '[type=submit]': control() };
    for (const field of ['net', 'vat', 'check', 'attachment', 'file-name', 'file-preview', 'file-remove'])
        ui['[data-' + field + ']'] = control();
    ui['[data-registration-error]'] = control();
    const form = {
        ...control(), closest: () => form, querySelector: key => ui[key], elements: { namedItem: key => fields[key] },
        dataset: { expected: '125.50', counter: '2', checkNumber: fetch ? '/check-number' : undefined, payment: '19' }
    };
    const rows = [];
    if (note) {
        Object.assign(form.dataset, { counter: '112', expected: '60.00', noteNet: '50.00', noteVat: '10.00' }, note);
        fields.reason = control('Отстъпка за доставката');
        fields.amount.value = form.dataset.expected.replace('.', ',');
        ui['[data-note-match]'] = control();
        ui['[data-file-error]'] = control();
    }
    if (sale) {
        Object.assign(form.dataset, { gross: '120000', advance: '36000', advanceNet: '30000', counter: '105' }, sale.data);
        fields.methodN = control('1');
        fields.zeroConfirmed = control();
        for (const key of ['sale-net', 'sale-vat', 'sale-total', 'match', 'pending-list', 'pending-warning', 'advance-link'])
            ui['[data-' + key + ']'] = control();
        ui['[data-sale-comparison]'] = form;
        const radios = [];
        for (const [credit, date, value, item = 91, quantity = 0] of sale.credits ?? []) {
            const checks = [control('included'), control('pending')];
            const states = { '[data-missing-date]': {}, '[data-later]': {}, '[data-options]': {} };
            const included = control(), pending = control();
            ui['[data-included="' + credit + '"]'] = included;
            ui['[data-pending="' + credit + '"]'] = pending;
            rows.push({ dataset: { credit, date, value, item, quantity }, checks, states, included, pending,
                querySelectorAll: () => checks, querySelector: key => states[key] });
            radios.push(...checks);
        }
        if (sale.deposit) {
            const choice = fields.advanceCheck = control();
            ui['[name="advanceCheck"]'] = choice;
            radios.push(choice);
        }
        const lines = (sale.lines ?? [[91, 1, form.dataset.gross]]).map(([saleLine, quantity, value]) => {
            const nodes = { 'dt del': {}, 'dd del': {}, '[data-quantity-left]': {}, '[data-value-left]': {} };
            return { dataset: { saleLine, quantity, value }, nodes, querySelector: key => nodes[key],
                toggleAttribute(key, value) { this[key] = value; } };
        });
        ui.lines = lines;
        form.querySelectorAll = key => key === '[data-credit]' ? rows : key === '[data-sale-line]' ? lines : radios;
    }
    const window = control();
    const revoked = [];
    runInNewContext(readFileSync(script, 'utf8'), {
        window, Blob, fetch, AbortSignal, document: { querySelector: () => form },
        URL: { createObjectURL: () => 'blob:' + revoked.length, revokeObjectURL: url => revoked.push(url) }
    });
    function set(field, value) { fields[field].value = value; fields[field].input(); }
    function attach(name = 'original.pdf', size = 100, type = 'application/pdf') {
        fields.original.files = [{ name, size, type }];
        fields.original.change();
    }
    function agree() { fields.confirmed.checked = true; fields.confirmed.change(); }
    function choose(index, value) {
        const { checks } = rows[index];
        for (const c of checks) c.checked = c.value === value;
        checks.find(c => c.checked).change();
    }
    return { ui, fields, set, attach, agree, window, revoked, rows, choose, submit: ui['[type=submit]'] };
}

test('file and confirmation are mandatory, and every changed field invalidates confirmation', () => {
    const { fields, set, attach, agree, submit, ui } = open();
    set('number', '0000000070');
    set('invoiceDate', '2026-03-01');
    agree();
    assert.equal(submit.disabled, true);
    attach();
    assert.equal(fields.confirmed.checked, false);
    agree();
    assert.equal(submit.disabled, false);
    for (const [field, value] of [['number', '0000000071'], ['invoiceDate', '2026-03-17'], ['amount', '125.50']]) {
        set(field, value);
        assert.equal(fields.confirmed.checked, false);
        assert.equal(submit.disabled, true);
        agree();
        assert.equal(submit.disabled, false);
    }
    assert.equal(ui['[data-net]'].value, '104,58');
    assert.equal(ui['[data-vat]'].value, '20,92');
    attach('replacement.png', 100, 'image/png');
    assert.equal(submit.disabled, true);
    agree();
    ui['[data-file-remove]'].click();
    assert.equal(submit.disabled, true);
    assert.equal(fields.confirmed.label.hidden, true);
    assert.equal(ui['[data-file-preview]'].href, undefined);
});

test('missing invoice details and original are marked invalid independently until supplied', () => {
    const { fields, set, attach, ui, submit } = open();
    for (const name of ['number', 'invoiceDate', 'original'])
        assert.equal(fields[name]['aria-invalid'], 'true', name);
    assert.equal(fields.amount['aria-invalid'], 'false');
    set('amount', '');
    assert.equal(fields.amount['aria-invalid'], 'true');
    for (const [name, value] of [['invoiceDate', '2026-03-10'], ['amount', '125.50'], ['number', '0000000010']]) {
        set(name, value);
        assert.equal(fields[name]['aria-invalid'], 'false', name);
        assert.equal(fields.original['aria-invalid'], 'true');
        assert.equal(submit.disabled, true);
    }
    attach();
    assert.equal(fields.original['aria-invalid'], 'false');
    set('number', '');
    assert.equal(fields.number['aria-invalid'], 'true');
    assert.equal(fields.confirmed.disabled, true);
    ui['[data-file-remove]'].click();
    assert.equal(fields.original['aria-invalid'], 'true');
    assert.equal(fields.number['aria-invalid'], 'true');
});

test('clearing the date takes priority over the next number and keeps the file for reconfirmation', () => {
    const { fields, ui, set, attach, agree, submit } = open();
    set('number', '0000000010');
    set('invoiceDate', '2026-03-10');
    attach();
    const original = fields.original.files[0];
    const preview = ui['[data-file-preview]'].href;
    agree();
    assert.equal(submit.disabled, false);
    set('invoiceDate', '');
    assert.equal(fields.invoiceDate['aria-invalid'], 'true');
    assert.match(ui['[data-check]'].textContent, /дата/iu);
    assert.doesNotMatch(ui['[data-check]'].textContent, /№0000000011/);
    assert.equal(fields.confirmed.checked, false);
    assert.equal(fields.confirmed.disabled, true);
    assert.equal(submit.disabled, true);
    set('invoiceDate', '2026-03-10');
    assert.equal(fields.invoiceDate['aria-invalid'], 'false');
    assert.match(ui['[data-check]'].textContent, /№0000000011/);
    assert.equal(fields.original.files[0], original);
    assert.equal(ui['[data-file-preview]'].href, preview);
    assert.equal(fields.confirmed.disabled, false);
    assert.equal(fields.confirmed.checked, false);
    assert.equal(submit.disabled, true);
    agree();
    assert.equal(submit.disabled, false);
});

test('invalid period, number, mismatched total or unsuitable file cannot be confirmed', () => {
    const { set, attach, fields, submit } = open();
    set('number', '0000000090');
    set('invoiceDate', '2026-03-01');
    attach();
    for (const [field, bad] of [['number', '90'], ['number', '0000000000'], ['number', '000000009X'],
        ['invoiceDate', '2026-02-28'], ['invoiceDate', '2026-03-18'], ['amount', '125.49']]) {
        const ok = fields[field].value;
        set(field, bad);
        assert.ok(fields[field].error);
        assert.equal(fields.confirmed.disabled, true);
        set(field, ok);
        assert.equal(fields.confirmed.disabled, false);
    }
    for (const [name, size, type] of [['fake.html', 100], ['empty.pdf', 0], ['huge.jpg', 5242881, 'image/jpeg'],
        ['mismatch.png', 100, 'image/jpeg'], ['unknown.pdf', 100, ''], ['renamed.pdf', 100, 'text/html']]) {
        attach(name, size, type);
        assert.equal(submit.disabled, true);
        assert.equal(fields.confirmed.disabled, true);
    }
    attach('copy.JPG', 500, 'image/jpeg');
    assert.equal(fields.confirmed.disabled, false);
});

test('checking an occupied number keeps the original attached when correcting it to a free number', async () => {
    const calls = [];
    const { ui, set, attach, fields, agree, submit } = open(async url => {
        calls.push(url);
        return { ok: true, json: async () => ({ available: url.endsWith('0000000003') }) };
    });
    set('invoiceDate', '2026-03-10');
    attach();
    set('number', '0000000002');
    assert.equal(fields.confirmed.disabled, true);
    await new Promise(setImmediate);
    assert.match(fields.number.error, /0000000002 вече е използван/);
    assert.equal(fields.confirmed.disabled, true);
    set('number', '0000000003');
    assert.equal(ui['[data-registration-error]'].hidden, true);
    assert.equal(fields.number.error, '');
    assert.equal(submit.disabled, true);
    await new Promise(setImmediate);
    assert.equal(fields.confirmed.disabled, false);
    assert.equal(fields.original.files[0].name, 'original.pdf');
    assert.match(ui['[data-check]'].textContent, /№0000000004/);
    agree();
    assert.equal(submit.disabled, false);
    assert.deepEqual(calls, ['/check-number?number=0000000002', '/check-number?number=0000000003']);
});

test('only a higher number announces the new sequence, including the final ten-digit number', () => {
    const { ui, set } = open();
    set('invoiceDate', '2026-03-10');
    set('number', '0000000010');
    assert.match(ui['[data-check]'].textContent, /№0000000011/);
    set('number', '0000000001');
    assert.match(ui['[data-check]'].textContent, /Сумата съвпада/);
    set('number', '9999999999');
    assert.match(ui['[data-check]'].textContent, /изчерпи номерацията/);
});

test('a late availability response cannot override a newer number or reset its confirmation', async () => {
    const pending = new Map();
    const { set, attach, fields, agree, submit } = open(url => new Promise(resolve =>
        pending.set(url.split('=')[1], available => resolve({ ok: true, json: async () => ({ available }) }))));
    set('invoiceDate', '2026-03-10');
    attach();
    set('number', '0000000002');
    set('number', '9999999999');
    pending.get('9999999999')(true);
    await new Promise(setImmediate);
    agree();
    pending.get('0000000002')(false);
    await new Promise(setImmediate);
    assert.equal(fields.number.error, '');
    assert.equal(submit.disabled, false);
    set('number', '0000000001');
    assert.equal(fields.confirmed.checked, false);
    assert.equal(submit.disabled, true);
});

test('the local preview URL is revoked on replacement and navigation, and restored forms require new consent', () => {
    const { set, attach, agree, ui, window, revoked, submit } = open();
    set('number', '0000000003');
    set('invoiceDate', '2026-03-10');
    attach();
    attach('copy.webp', 5242880, 'image/webp');
    assert.equal(ui['[data-file-preview]'].href, 'blob:1');
    agree();
    assert.equal(submit.disabled, false);
    window.pagehide();
    assert.deepEqual(revoked, ['blob:0', 'blob:1']);
    window.pageshow({ persisted: true });
    assert.equal(ui['[data-file-preview]'].href, 'blob:2');
    assert.equal(submit.disabled, true);
});

function saleForm(amount, options = {}) {
    const form = open(null, options);
    form.set('number', '0000000110');
    form.set('invoiceDate', '2026-03-10');
    form.set('amount', amount);
    form.attach();
    return form;
}

test('external sale deducts frozen advances after VAT rounding on the corrected sale', () => {
    assert.deepEqual(saleTotals(120000, 0, 60000, 50000), { amount: 60000, net: 50000, vat: 10000 });
    assert.deepEqual(saleTotals(120000, 6000, 36000, 30000), { amount: 78000, net: 65000, vat: 13000 });
    const { ui, agree, submit } = saleForm('0,03', { data: { gross: '6', advance: '3', advanceNet: '3' } });
    assert.equal(ui['[data-net]'].value, '0,02');
    assert.equal(ui['[data-vat]'].value, '0,01');
    agree();
    assert.equal(submit.disabled, false);
});

test('same-day equal discounts need separate explicit decisions even when the amount matches', () => {
    const { fields, ui, rows, choose, agree, submit } = saleForm('780', { credits: [
        [326, '2026-03-10', 6000], [327, '2026-03-10', 6000]
    ] });
    assert.equal(ui['[data-sale-total]'].textContent, '—');
    assert.equal(fields.confirmed.disabled, true);
    choose(0, 'included');
    assert.equal(fields.confirmed.disabled, true);
    choose(1, 'pending');
    assert.equal(rows[0].included.hidden, false);
    assert.equal(rows[1].pending.hidden, false);
    assert.equal(ui['[data-pending-list]'].hidden, false);
    assert.equal(ui['[data-sale-total]'].textContent, '780,00 €');
    agree();
    assert.equal(submit.disabled, false);
    choose(1, 'included');
    assert.equal(fields.confirmed.checked, false);
    assert.equal(submit.disabled, true);
    assert.equal(ui['[data-pending-list]'].hidden, true);
    assert.match(fields.amount.error, /720,00/);
    choose(0, 'pending');
    assert.equal(rows[0].included.hidden, true);
    assert.equal(rows[0].pending.hidden, false);
    assert.equal(rows[1].included.hidden, false);
    assert.equal(submit.disabled, true);
    agree();
    assert.equal(submit.disabled, false);
});

test('later credits stay pending and disabled, changing the date or replacing the original resets decisions', () => {
    const { fields, rows, choose, set, attach, agree, submit } = saleForm('780', { credits: [
        [326, '2026-03-08', 6000], [327, '2026-03-11', 12000]
    ] });
    assert.equal(rows[1].pending.hidden, false);
    assert.equal(rows[1].states['[data-later]'].hidden, false);
    assert.ok(rows[1].checks.every(c => c.disabled && !c.checked));
    choose(0, 'included');
    agree();
    assert.equal(submit.disabled, false);
    set('invoiceDate', '2026-03-11');
    assert.equal(submit.disabled, true);
    assert.ok(rows.every(r => r.checks.every(c => !c.disabled && !c.checked)));
    choose(0, 'included');
    choose(1, 'pending');
    agree();
    assert.equal(submit.disabled, false);
    attach('replacement.pdf');
    assert.ok(rows.every(r => r.checks.every(c => !c.checked)));
    assert.equal(submit.disabled, true);
    set('invoiceDate', '');
    assert.ok(rows.every(r => !r.states['[data-missing-date]'].hidden && r.checks.every(c => c.disabled)));
    assert.equal(fields.original.files[0].name, 'replacement.pdf');
});

test('external sale method and number changes preserve the file but cancel confirmation', () => {
    const { ui, fields, agree, submit, set } = saleForm('840,00');
    agree();
    assert.match(ui['[data-check]'].textContent, /0000000111/);
    fields.methodN.value = '2';
    fields.methodN.change();
    assert.equal(submit.disabled, true);
    agree();
    set('number', '0000000103');
    assert.equal(submit.disabled, true);
    assert.match(ui['[data-check]'].textContent, /0000000106/);
    assert.equal(fields.original.files[0].name, 'original.pdf');
    agree();
    assert.equal(submit.disabled, false);
    fields.methodN.value = '';
    fields.methodN.change();
    assert.equal(fields.confirmed.disabled, true);
});

test('unbilled deposits require the independent no-invoice decision', () => {
    const { fields, ui, submit, agree } = saleForm('1200', { deposit: true, data: { advance: '0', advanceNet: '0' } });
    for (const value of ['', 'external', 'pending', 'none']) {
        fields.advanceCheck.value = value;
        fields.advanceCheck.change();
        assert.equal(ui['[data-advance-link]'].hidden, value !== 'external');
        assert.equal(fields.confirmed.disabled, value !== 'none');
    }
    agree();
    assert.equal(submit.disabled, false);
    fields.advanceCheck.value = 'pending';
    fields.advanceCheck.change();
    assert.equal(submit.disabled, true);
});

test('exact coverage requires zero confirmation, excess advances or invalid residual VAT block linking', () => {
    const { fields, submit, set, agree } = saleForm('0', { data: { advance: '120000', advanceNet: '100000' } });
    assert.equal(fields.zeroConfirmed.label.hidden, false);
    assert.equal(fields.zeroConfirmed.required, true);
    agree();
    assert.equal(submit.disabled, true);
    fields.zeroConfirmed.checked = true;
    fields.zeroConfirmed.change();
    assert.equal(submit.disabled, false);
    set('amount', '0,00');
    assert.equal(fields.zeroConfirmed.checked, false);
    assert.equal(submit.disabled, true);
    for (const data of [{ advance: '120001', advanceNet: '100001' }, { advance: '120000', advanceNet: '99999' }]) {
        const blocked = saleForm('0', { data });
        assert.equal(blocked.fields.confirmed.disabled, true);
        assert.equal(blocked.submit.disabled, true);
    }
});

test('item comparison combines a price reduction and returns without discarding a residual amount', () => {
    const { ui, fields, choose, set, agree, submit } = saleForm('660', {
        lines: [[91, 2, 24000], [92, 1, 96000]],
        credits: [[326, '2026-03-08', 6000, 91], [327, '2026-03-10', 18000, 91, 2]]
    });
    const [chair, rest] = ui.lines;
    choose(0, 'pending');
    choose(1, 'included');
    assert.equal(chair['data-invalid'], true);
    assert.equal(fields.confirmed.disabled, true);
    assert.equal(chair.nodes['[data-quantity-left]'].textContent, '0');
    assert.equal(chair.nodes['[data-value-left]'].textContent, '60,00 €');
    choose(0, 'included');
    assert.equal(chair['data-invalid'], false);
    assert.equal(chair.nodes['[data-value-left]'].textContent, '0,00 €');
    assert.equal(chair.nodes['dt del'].hidden, false);
    assert.equal(chair.nodes['dd del'].hidden, false);
    assert.equal(rest.nodes['dt del'].hidden, true);
    assert.equal(rest.nodes['dd del'].hidden, true);
    set('amount', '600');
    agree();
    assert.equal(submit.disabled, false);
    choose(1, 'pending');
    assert.equal(chair.nodes['dt del'].hidden, true);
    assert.equal(chair.nodes['[data-quantity-left]'].textContent, '2');
    assert.equal(chair.nodes['[data-value-left]'].textContent, '180,00 €');
    assert.equal(submit.disabled, true);
});

test('proportional returns require their preceding price change, with positive half cents rounded up', () => {
    const { ui, fields, choose, agree, submit } = saleForm('749,99', {
        lines: [[91, 2, 24000], [92, 1, 96000]],
        credits: [[327, '2026-03-10', 9001, 91, 1], [326, '2026-03-10', 5999, 91]]
    });
    choose(0, 'included');
    choose(1, 'pending');
    assert.equal(ui.lines[0]['data-invalid'], true);
    assert.equal(fields.confirmed.disabled, true);
    assert.match(ui['[data-check]'].textContent, /количествата/);
    choose(1, 'included');
    assert.equal(ui.lines[0]['data-invalid'], false);
    assert.equal(ui.lines[0].nodes['[data-value-left]'].textContent, '90,00 €');
    fields.amount.value = '690';
    fields.amount.input();
    agree();
    assert.equal(submit.disabled, false);
});

test('pending credits over the old invoice balance show a warning and allow the original to be recorded', () => {
    for (const [amount, advance, advanceNet, warning] of [
        ['0', '120000', '100000', true], ['90', '111000', '92500', true], ['120', '108000', '90000', false]
    ]) {
        const { ui, fields, agree, submit } = saleForm(amount, {
            data: { advance, advanceNet }, credits: [[326, '2026-03-12', 6000], [327, '2026-03-13', 6000]]
        });
        assert.equal(ui['[data-pending-warning]'].hidden, !warning);
        if (amount === '0') {
            fields.zeroConfirmed.checked = true;
            fields.zeroConfirmed.change();
        }
        agree();
        assert.equal(submit.disabled, false);
    }
});

test('external credit note accepts an exact positive correction and a non-blank reason up to 500 characters', () => {
    const { ui, fields, set, attach, agree, submit } = open(null, null, {});
    assert.match(ui['[data-check]'].textContent, /датата на известието/);
    set('number', '0000000115');
    set('invoiceDate', '2026-03-01');
    assert.match(ui['[data-check]'].textContent, /0000000116/);
    assert.equal(submit.disabled, true);
    attach();
    for (const bad of ['', ' ', 'а'.repeat(501)]) {
        set('reason', bad);
        assert.equal(fields.reason['aria-invalid'], 'true');
        assert.equal(fields.confirmed.disabled, true);
        assert.match(ui['[data-check]'].textContent, /основанието/);
    }
    set('reason', 'а'.repeat(500));
    assert.equal(fields.reason.error, '');
    agree();
    assert.equal(submit.disabled, false);
    set('reason', 'Връщане на аванс');
    assert.equal(fields.confirmed.checked, false);
    assert.equal(submit.disabled, true);
    for (const bad of ['', '0', '-60', '59.99', '60,01', '60.000', '6e1']) {
        set('amount', bad);
        assert.equal(fields.amount['aria-invalid'], 'true');
        assert.equal(fields.confirmed.disabled, true);
        assert.match(ui['[data-note-match]'].textContent, /Проверете/);
    }
    for (const good of ['60', '60.00', '60,0']) {
        set('amount', good);
        assert.equal(fields.confirmed.checked, false);
        assert.match(ui['[data-note-match]'].textContent, /съвпадат/);
        agree();
        assert.equal(submit.disabled, false);
    }
});

test('the last external refund credit keeps the exact residual basis instead of recomputing VAT', () => {
    const { set, attach, fields, ui, agree, submit } = open(null, null, { expected: '50.00', noteNet: '41.66', noteVat: '8.34' });
    set('number', '0000000108');
    set('invoiceDate', '2026-03-17');
    attach();
    assert.match(ui['[data-check]'].textContent, /0000000113/);
    for (const value of ['50.00', '50', '50,0']) {
        set('amount', value);
        assert.equal(ui['[data-net]'].value, '41,66');
        assert.equal(ui['[data-vat]'].value, '8,34');
        agree();
        assert.equal(submit.disabled, false);
    }
    set('invoiceDate', '2026-02-28');
    assert.equal(fields.invoiceDate['aria-invalid'], 'true');
    assert.equal(fields.confirmed.checked, false);
    set('invoiceDate', '2026-03-18');
    assert.equal(submit.disabled, true);
    set('invoiceDate', '2026-03-01');
    assert.equal(fields.confirmed.disabled, false);
    assert.equal(submit.disabled, true);
    assert.equal(fields.original.files[0].name, 'original.pdf');
});

test('external note retains the selected file on duplicate correction and clears consent on file changes', async () => {
    const { ui, set, attach, fields, agree, submit } = open(async url => ({
        ok: true, json: async () => ({ available: url.endsWith('0000000115') })
    }), null, {});
    attach('invalid.pdf', 100, 'text/html');
    assert.match(ui['[data-file-error]'].textContent, /5 MB/);
    assert.equal(fields.confirmed.label.hidden, true);
    attach('original.webp', 5242880, 'image/webp');
    assert.equal(ui['[data-file-error]'].textContent, '');
    const file = fields.original.files[0];
    set('invoiceDate', '2026-03-12');
    set('number', '0000000112');
    await new Promise(setImmediate);
    assert.match(fields.number.error, /вече е използван/);
    assert.equal(fields.confirmed.disabled, true);
    set('number', '0000000115');
    assert.equal(fields.confirmed.disabled, true);
    await new Promise(setImmediate);
    assert.equal(fields.original.files[0], file);
    agree();
    assert.equal(submit.disabled, false);
    attach('other.png', 100, 'image/png');
    assert.equal(fields.confirmed.checked, false);
    assert.equal(submit.disabled, true);
    agree();
    ui['[data-file-remove]'].click();
    assert.equal(submit.disabled, true);
    assert.equal(fields.confirmed.label.hidden, true);
});
