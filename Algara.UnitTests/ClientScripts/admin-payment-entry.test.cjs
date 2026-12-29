const test = require('node:test');
const assert = require('node:assert/strict');
const { readFileSync } = require('node:fs');
const { runInNewContext } = require('node:vm');
const source = readFileSync(require.resolve('../../Algara.Web/wwwroot/js/payments.js'), 'utf8');

function fixture(nested, withPapers = false) {
    const field = value => ({ value, addEventListener(type, handler) { this[type] = handler; } });
    const kind = field('0'), method = field('12'), original = field(''), reason = field(''), methodSection = {}, reversal = {};
    const amount = field(''), confirmDebt = field(''), hint = {}, shown = {};
    const paper = field(''), sourceLabel = { dataset: { original: 'Запис', refund: 'От постъпление' } };
    paper.options = [
        { value: '', dataset: {} },
        { value: '2', dataset: { kind: '0', availableCents: '16898', available: '168,98' } },
        { value: '7', dataset: { kind: '2', availableCents: '32000', available: '320,00' } },
        { value: '8', dataset: { kind: '2', availableCents: '19949', available: '199,49' } }
    ];
    Object.defineProperty(paper, 'selectedOptions', { get() { return paper.options.filter(x => x.value === this.value); } });
    const warning = { querySelector: key => key === '[data-debt-amount]' ? shown : null };
    original.options = [
        { value: '', dataset: {} },
        { value: '1', dataset: { canCorrect: 'true', canRefund: 'true', method: 'Каса', debtThreshold: '32000', correctionCents: '76898', correctionLimit: '768,98', refundCents: '32000', refundLimit: '320,00' } },
        { value: '2', dataset: { canCorrect: 'true', canRefund: 'false', method: 'POS', correctionLimit: '23,50', refundLimit: '0,00' } },
        { value: '3', dataset: { canCorrect: 'false', canRefund: 'true', method: 'Център', correctionLimit: '0,00', refundCents: '2130', refundLimit: '21,30' } }
    ];
    original.replaceChildren = (...options) => { original.options = options; };
    Object.defineProperty(original, 'selectedOptions', { get() { return original.options.filter(x => x.value === this.value); } });
    const limit = { dataset: { label: 'До', balance: '90,40' } };
    const threshold = {}, ready = {}, wait = {}, missing = {};
    const preview = {
        dataset: { shortfallCents: '4520', limitCents: '9040' },
        querySelector(key) {
            return { '[data-receipt-threshold]': threshold, '[data-receipt-ready]': ready,
                '[data-receipt-wait]': wait, '[data-receipt-missing]': missing }[key];
        }
    };
    const note = { dataset: { note: 'Бележка', reason: 'Причина' } };
    const form = {
        closest: () => null,
        querySelector(key) {
            return { '[name="Kind"]': kind, '[name="MethodN"]': method, '[name="ReversesN"]': original,
                '[name="Note"]': reason, '[data-payment-method]': methodSection, '[data-reversal]': reversal,
                '[data-settlement-document]': withPapers ? paper : null, '[data-source-label]': sourceLabel,
                '[data-debt-warning]': warning, '[name="Amount"]': amount, '[name="ConfirmDebt"]': confirmDebt,
                '[data-receipt-preview]': preview, '[data-correction-hint]': hint, '[data-payment-limit]': limit, '[data-payment-note]': note }[key];
        }
    };
    const root = { querySelector: key => key === '[data-payment-form]' ? form : null };
    const events = [];
    runInNewContext(source, {
        document: { documentElement: { lang: 'bg' }, querySelector: nested ? () => null : root.querySelector, querySelectorAll: () => [],
            addEventListener: (key, call) => { if (key === 'admin:editor') events.push(call); } }
    });
    if (nested) events.forEach(handler => handler({ detail: { root } }));
    return { kind, method, original, paper, sourceLabel, reason, methodSection, reversal, limit, note, amount, confirmDebt, shown, warning, hint,
        preview, threshold, ready, wait, missing };
}

for (const nested of [true, false]) {
    test('only valid incoming amounts preview confirmation ' + (nested ? 'in the side panel' : 'on the full page'), () => {
        const { kind, amount, preview, threshold, ready, wait, missing } = fixture(nested);
        const enter = value => { amount.value = value; amount.input(); };
        assert.equal(threshold.hidden, false);
        enter('45,19');
        assert.equal(missing.textContent, '0,01 €');
        assert.equal(wait.hidden, false);
        assert.equal(ready.hidden, true);
        for (const value of ['45.20', '90,40']) {
            enter(value);
            assert.equal(ready.hidden, false);
            assert.equal(wait.hidden, true);
        }
        for (const value of ['', '0', '-1', '45,199', '90,41']) {
            enter(value);
            assert.equal(threshold.hidden, false);
            assert.equal(ready.hidden, true);
            assert.equal(wait.hidden, true);
        }
        preview.dataset.shortfallCents = '0';
        enter(',01');
        assert.equal(ready.hidden, false);
        for (const next of ['1', '2', '']) {
            kind.value = next;
            kind.change();
            assert.equal(preview.hidden, true);
        }
    });

    test('payment entry refreshes limits and eligible operations ' + (nested ? 'in the side panel' : 'on the full page'), () => {
        const { kind, method, original, reason, methodSection, reversal, limit, note } = fixture(nested);
        assert.equal(limit.textContent, 'До 90,40 €');
        assert.equal(reversal.hidden, true);
        kind.value = '1';
        kind.change();
        assert.equal(methodSection.hidden, true);
        assert.equal(method.disabled, true);
        assert.equal(reason.required, true);
        assert.equal(note.textContent, 'Причина');
        assert.deepEqual(original.options.map(o => o.value), ['', '1', '2']);
        original.value = '2';
        original.change();
        assert.equal(limit.textContent, 'До 23,50 € · POS');
        kind.value = '2';
        kind.change();
        assert.equal(original.value, '');
        assert.equal(method.disabled, false);
        assert.equal(method.value, '12');
        assert.equal(method.required, true);
        assert.deepEqual(original.options.map(o => o.value), ['', '1', '3']);
        original.value = '1';
        original.change();
        assert.equal(limit.textContent, 'До 320,00 €');
    });

    test('debt warning needs an explicit fresh confirmation ' + (nested ? 'in the side panel' : 'on the full page'), () => {
        const { kind, method, original, limit, amount, confirmDebt, shown, warning, hint } = fixture(nested);
        kind.value = '';
        kind.change();
        assert.equal(method.disabled, true);
        assert.equal(limit.textContent, '');
        kind.value = '2';
        original.value = '1';
        kind.change();
        amount.value = '320,01';
        amount.input();
        assert.equal(warning.hidden, true);
        assert.equal(hint.hidden, true);
        kind.value = '1';
        kind.change();
        assert.equal(hint.hidden, false);
        assert.equal(warning.hidden, false);
        assert.equal(shown.textContent, '0,01 €');
        assert.equal(confirmDebt.required, true);
        assert.equal(confirmDebt.disabled, false);
        confirmDebt.checked = true;
        amount.value = '320.020';
        amount.input();
        assert.equal(shown.textContent, '0,02 €');
        assert.equal(confirmDebt.checked, false);
        for (const value of ['320', '319,99', '768,99', '320.001', '']) {
            amount.value = value;
            amount.input();
            assert.equal(warning.hidden, true);
            assert.equal(confirmDebt.disabled, true);
            assert.equal(confirmDebt.required, false);
        }
        amount.value = '321';
        amount.input();
        confirmDebt.checked = true;
        original.value = '2';
        original.change();
        assert.equal(warning.hidden, true);
        assert.equal(confirmDebt.checked, false);
        original.value = '1';
        original.change();
        confirmDebt.checked = true;
        kind.value = '2';
        kind.change();
        assert.equal(warning.hidden, true);
        assert.equal(confirmDebt.checked, false);
    });

    test('document and original payment are independent selections ' + (nested ? 'in the side panel' : 'on the full page'), () => {
        const { kind, original, paper, limit, sourceLabel } = fixture(nested, true);
        assert.equal(paper.value, '2');
        assert.equal(limit.textContent, 'До 168,98 €');
        kind.value = '2';
        kind.change();
        assert.equal(paper.value, '');
        assert.equal(limit.textContent, '');
        assert.equal(sourceLabel.textContent, 'От постъпление');
        paper.value = '8';
        paper.change();
        original.value = '1';
        original.change();
        assert.equal(limit.textContent, 'До 199,49 €');
        original.value = '3';
        original.change();
        assert.equal(limit.textContent, 'До 21,30 €');
        paper.value = '2';
        paper.change();
        assert.equal(kind.value, '0');
        assert.equal(original.disabled, true);
        paper.value = '7';
        paper.change();
        assert.equal(kind.value, '2');
        assert.equal(paper.required, true);
        assert.equal(limit.textContent, 'До 21,30 €');
        kind.value = '1';
        kind.change();
        assert.equal(paper.disabled, true);
        assert.equal(paper.value, '');
        assert.equal(sourceLabel.textContent, 'Запис');
        paper.options[3].disabled = true;
        kind.value = '2';
        kind.change();
        assert.equal(paper.value, '7');
    });

    test('same original switches between the overpayment and correction limits ' + (nested ? 'in the side panel' : 'on the full page'), () => {
        const { kind, original, limit } = fixture(nested);
        kind.value = '2';
        original.value = '1';
        kind.change();
        assert.equal(limit.textContent, 'До 320,00 €');
        kind.value = '1';
        kind.change();
        assert.equal(original.value, '1');
        assert.equal(limit.textContent, 'До 768,98 € · Каса');
        kind.value = '2';
        kind.change();
        assert.equal(limit.textContent, 'До 320,00 €');
        original.value = '3';
        original.change();
        assert.equal(limit.textContent, 'До 21,30 €');
        kind.value = '1';
        kind.change();
        assert.equal(original.value, '');
        assert.equal(limit.textContent, '');
    });
}
