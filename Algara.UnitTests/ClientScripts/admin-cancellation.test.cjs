const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const vm = require('node:vm');
const script = name => fs.readFileSync(require.resolve('../../Algara.Web/wwwroot/js/admin-' + name + '.js'), 'utf8');

function node(props = {}) {
    const listeners = {};
    return {
        value: '', dataset: {}, checked: false, ...props,
        addEventListener(type, fn) { (listeners[type] ??= []).push(fn); },
        fire(type, details = {}) {
            let prevented = false;
            for (const fn of listeners[type] ?? []) fn({ ...details, preventDefault() { prevented = true; } });
            return !prevented;
        }
    };
}

function form(kind = 'client', checks = 0, dataProblem = '', operatorProblem = '', canReplace = true) {
    const fields = { Kind: node({ value: kind, focus() {} }), Reason: node({ focus() {}, select() {} }), Journal: node() };
    const controls = {}, choices = [], links = [], window = node({ scrollTo() {} });
    for (const key of ['name', 'reason', 'replace', 'kept', 'message', 'title', 'balance']) {
        controls['[data-cancel-' + key + ']'] = node();
    }
    const buyer = node({ getAttribute: () => 'matches' }), create = node();
    if (kind === 'text') fields.Grounds = node();
    else {
        controls['[data-cancel-problem]'] = node({ dataset: { cancelProblem: dataProblem } });
        controls['[data-operator-problem]'] = node({ dataset: { operatorProblem } });
        controls['[data-cancel-switch]'] = node();
        controls['[data-cancel-operator]'] = node();
        fields.RecipientN = node();
        fields.RetainedN = node();
        fields.Verified = node();
        for (const key of ['client', 'duplicate', 'data', 'amount', 'operator']) {
            choices.push(node({ dataset: { cancelKind: key }, tagName: ['client', 'duplicate'].includes(key) ? 'FIELDSET' : 'DIV' }));
        }
        for (const key of ['12', '13']) links.push(node({ dataset: { cancelLink: key } }));
        controls['[data-customer-query]'] = buyer;
        controls['[data-selected-customer]'] = node({ dataset: { url: '/recipient' }, replaceChildren() {} });
        controls['[data-sale-new]'] = create;
    }
    if (!canReplace) {
        delete controls['[data-cancel-replace]'];
        delete controls['[data-cancel-name]'];
        delete controls['[data-customer-query]'];
    }
    const submit = controls['button[type=submit]'] = node();
    const select = selector => controls[selector];
    const editor = controls['[data-cancellation-picker]'] = node({
        elements: Object.fromEntries(Object.entries(fields).map(([k, v]) => ['Input.' + k, v])),
        querySelector: select, querySelectorAll: key => key === '[data-cancel-kind]' ? choices : links
    });
    if (fields.RecipientN) fields.RecipientN.dispatchEvent = e => editor.fire(e.type, { target: fields.RecipientN });
    const checkboxes = Array.from({ length: checks }, () => node());
    const confirmButton = node();
    const confirm = node({ querySelector: () => confirmButton, querySelectorAll: () => checkboxes });
    const edit = node();
    if (checks) {
        editor.hidden = true;
        controls['[data-cancel-preview]'] = node({ remove() { this.removed = true; } });
        controls['[data-cancel-edit]'] = edit;
        controls['[data-cancel-confirm]'] = confirm;
    }
    const context = {
        document: node({ querySelector: select, getElementById: () => node({ replaceChildren() {} }) }),
        window, Event, URL, location: { href: 'https://example.test/' }, clearTimeout,
        fetch: async () => ({ ok: true, text: async () => 'Получател' })
    };
    vm.runInNewContext(script('standalone'), context);
    vm.runInNewContext(script('cancellation'), context);
    return {
        fields, choices, links, select, editor, submit, buyer, create, window, checkboxes, confirmButton, confirm, edit,
        set(name, value) {
            if (name === 'Verified') fields[name].checked = value;
            else fields[name].value = value;
            editor.fire('change', { target: fields[name] });
        }
    };
}

test('cancel-only editors work without replacement controls before and after preview', () => {
    const f = form('operator', 1, '', '', false);
    assert.equal(f.fields.Reason.value, 'Операторска грешка');
    assert.equal(f.submit.disabled, true);
    f.set('Journal', 'no');
    assert.equal(f.submit.disabled, false);
    f.edit.fire('click');
    assert.equal(f.select('[data-cancel-title]').textContent, 'Анулиране');
    assert.equal(f.editor.hidden, false);
});

test('replacement uses the shared recipient picker and clears the selected ID after typing', () => {
    const ui = form();
    ui.set('Reason', 'Грешен получател');
    ui.set('Journal', 'no');
    assert.equal(ui.submit.disabled, true);
    ui.create.fire('sale-recipient-created', { detail: { n: 51, name: 'Фирма' } });
    assert.equal(ui.fields.RecipientN.value, 51);
    assert.equal(ui.select('[data-cancel-name]').textContent, 'Фирма');
    assert.equal(ui.submit.disabled, false);
    ui.buyer.value = '';
    ui.buyer.fire('input');
    ui.editor.fire('input');
    assert.equal(ui.fields.RecipientN.value, '');
    assert.equal(ui.submit.disabled, true);
    assert.equal(ui.editor.fire('submit'), false);
});

test('same-company data requires a reason and a known journal status, price change directs to notes', () => {
    const ui = form('data');
    ui.set('Reason', ' ');
    ui.set('Journal', 'no');
    assert.equal(ui.submit.disabled, true);
    ui.set('Reason', 'Адрес');
    assert.equal(ui.submit.disabled, false);
    ui.set('Journal', 'unknown');
    assert.equal(ui.submit.disabled, true);
    ui.set('Journal', 'yes');
    assert.equal(ui.submit.disabled, false);
    assert.match(ui.select('[data-cancel-message]').textContent, /протокол/);
    ui.set('Kind', 'amount');
    assert.equal(ui.submit.disabled, true);
    assert.equal(ui.select('[data-cancel-reason]').disabled, true);
    assert.equal(ui.select('[data-cancel-replace]').hidden, true);
});

test('unchanged company details cannot be used for a replacement', () => {
    const ui = form('data', 0, 'Без промяна');
    ui.set('Reason', 'Адрес');
    ui.set('Journal', 'no');
    assert.equal(ui.submit.disabled, true);
    assert.equal(ui.select('[data-cancel-message]').textContent, 'Без промяна');
});

test('operator error keeps the original sale, needs no recipient and requires a negative journal answer', () => {
    const ui = form();
    assert.equal(ui.fields.Kind.value, 'client');
    ui.set('Kind', 'operator');
    assert.equal(ui.fields.Reason.value, 'Операторска грешка');
    assert.equal(ui.choices[0].disabled, true);
    assert.equal(ui.choices[1].disabled, true);
    assert.equal(ui.select('[data-cancel-replace]').hidden, true);
    assert.equal(ui.select('[data-cancel-balance]').hidden, false);
    assert.equal(ui.submit.disabled, true);
    ui.set('Journal', 'yes');
    assert.equal(ui.editor.fire('submit'), false);
    assert.match(ui.select('[data-cancel-message]').textContent, /счетоводството/);
    ui.set('Journal', 'unknown');
    assert.equal(ui.editor.fire('submit'), false);
    assert.match(ui.select('[data-cancel-message]').textContent, /двата ДДС дневника/);
    ui.set('Journal', 'no');
    assert.equal(ui.submit.disabled, false);
    assert.equal(ui.select('[data-cancel-message]').hidden, true);
    assert.equal(ui.editor.fire('submit'), true);
});

test('operator error removes only the untouched suggestion when another reason is selected', () => {
    const ui = form();
    ui.set('Kind', 'operator');
    ui.set('Kind', 'client');
    assert.equal(ui.fields.Reason.value, '');
    ui.set('Reason', 'Фактурата е издадена по погрешка');
    ui.set('Kind', 'operator');
    assert.equal(ui.fields.Reason.value, 'Фактурата е издадена по погрешка');
    ui.set('Reason', 'Причина от служител');
    ui.set('Kind', 'data');
    assert.equal(ui.fields.Reason.value, 'Причина от служител');
    ui.set('Kind', 'operator');
    ui.set('Journal', 'no');
    ui.set('Reason', '');
    assert.equal(ui.submit.disabled, true);
    ui.set('Kind', 'amount');
    ui.set('Kind', 'operator');
    assert.equal(ui.fields.Reason.value, '');
    assert.equal(ui.submit.disabled, true);
});

for (const kind of ['amount', 'data']) {
    test('blocked ' + kind + ' offers explicit operator choice without changing the saved journal answer', () => {
        const ui = form(kind, 0, 'Без промяна');
        ui.set('Journal', 'yes');
        assert.equal(ui.submit.disabled, true);
        assert.equal(ui.select('[data-cancel-switch]').hidden, false);
        ui.select('[data-cancel-operator]').fire('click');
        assert.equal(ui.fields.Kind.value, 'operator');
        assert.equal(ui.select('[data-cancel-switch]').hidden, true);
        assert.equal(ui.fields.Reason.value, 'Операторска грешка');
        assert.equal(ui.select('[data-cancel-reason]').disabled, false);
        assert.equal(ui.submit.disabled, true);
        ui.set('Journal', 'no');
        assert.equal(ui.submit.disabled, false);
    });
}

test('operator error removes the unpaid standalone balance but cannot cancel a paid or handed-over bill', () => {
    const ui = form();
    ui.select('[data-cancel-balance]').dataset.standalone = 'yes';
    ui.set('Kind', 'operator');
    ui.set('Journal', 'no');
    assert.equal(ui.select('[data-cancel-balance]').hidden, true);
    assert.equal(ui.submit.disabled, false);
    for (const reason of ['Има предаване', 'Има плащане']) {
        const blocked = form('client', 0, '', reason);
        blocked.set('Kind', 'operator');
        blocked.set('Journal', 'no');
        assert.equal(blocked.editor.fire('submit'), false);
        assert.equal(blocked.select('[data-cancel-message]').textContent, reason);
    }
});

test('duplicates require specific verification for the retained invoice and reject journal entries', () => {
    const ui = form();
    ui.set('Kind', 'duplicate');
    assert.deepEqual(ui.choices.slice(0, 2).map(c => c.disabled), [true, false]);
    assert.equal(ui.select('[data-cancel-balance]').hidden, true);
    assert.equal(ui.select('[data-cancel-kept]').hidden, false);
    ui.set('Reason', 'Дубликат');
    ui.set('Journal', 'no');
    ui.set('RetainedN', '12');
    assert.equal(ui.submit.disabled, true);
    ui.set('Verified', true);
    assert.equal(ui.submit.disabled, false);
    ui.set('RetainedN', '13');
    assert.deepEqual(ui.links.map(x => x.hidden), [true, false]);
    assert.equal(ui.fields.Verified.checked, false);
    assert.equal(ui.submit.disabled, true);
    ui.set('Verified', true);
    ui.set('Journal', 'yes');
    assert.equal(ui.submit.disabled, true);
    ui.set('Kind', 'data');
    assert.equal(ui.fields.Verified.checked, false);
    assert.equal(ui.choices[1].disabled, true);
});

test('issued credit and debit notes require corrected grounds without a recipient picker', () => {
    const ui = form('text');
    ui.set('Journal', 'no');
    ui.set('Reason', 'Грешно основание');
    ui.set('Grounds', '  ');
    assert.equal(ui.submit.disabled, true);
    ui.fields.Grounds.dataset.original = 'Монтаж';
    ui.set('Grounds', ' Монтаж ');
    assert.equal(ui.submit.disabled, true);
    ui.set('Grounds', 'Допълнителен монтаж');
    assert.equal(ui.editor.fire('submit'), true);
    assert.equal(ui.submit.disabled, true);
});

for (const count of [1, 2]) {
    test('confirmation with ' + count + ' required checkbox(es) prevents resubmit and resets on page restore', () => {
        const ui = form('data', count);
        for (const checkbox of ui.checkboxes) {
            assert.equal(ui.confirm.fire('submit'), false);
            checkbox.checked = true;
            ui.confirm.fire('change');
        }
        assert.equal(ui.confirm.fire('submit'), true);
        assert.equal(ui.confirm.fire('submit'), false);
        ui.window.fire('pageshow');
        assert.equal(ui.confirmButton.disabled, true);
        assert.ok(ui.checkboxes.every(c => !c.checked));
        ui.edit.fire('click');
        assert.equal(ui.editor.hidden, false);
        assert.equal(ui.select('[data-cancel-preview]').removed, true);
    });
}
