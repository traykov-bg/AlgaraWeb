const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const vm = require('node:vm');
const script = fs.readFileSync(require.resolve('../../Algara.Web/wwwroot/js/admin-sales-report.js'), 'utf8');

function source(id, gross, options = {}) {
    const net = Math.round(gross * 5 / 6), vat = gross - net;
    return {
        key: 'd' + id, no: String(id), order: id + 100, documentN: id, buyer: 'Ива', kind: 'person',
        type: 'sale', day: '2026-12-14', store: 'Цех', paid: 0, requires: [], rate: 20,
        net, vat, gross, lines: [{ productN: id, variantN: id, sku: 'A' + id, name: 'Стол ' + id,
            qty: 1, unit: 'бр.', rate: 20, net, vat, gross }], ...options
    };
}

function page(documents, data = {}, { store = new Map(), actor = 'a', canClose = true, canPrint = true, error = false } = {}) {
    const element = props => ({
        ...props, dataset: {}, innerHTML: '', focus() {}, scrollIntoView() {}, getBoundingClientRect: () => ({ top: 0 }),
        addEventListener(type, cb) { this[type] = cb; }, showModal() { this.open = true; }, close() { this.open = false; }
    });
    const root = element();
    Object.assign(root.dataset, { actor, canPrint: canPrint ? '1' : '0', period: '/sales-report', document: '/documents/0', error: error ? '1' : '0' });
    const nodes = new Map();
    const get = id => {
        if (!nodes.has(id)) nodes.set(id, element({ id }));
        return nodes.get(id);
    };
    get('sales-report-data').textContent = JSON.stringify({
        companyN: 6, company: 'Фирма', month: '2026-12', through: '2026-12-31',
        version: 'v1', omitted: [], included: [], documents, ...data
    });
    const button = element();
    const form = element({ elements: { Confirmed: element({ id: '' }), Included: {}, Omitted: {} }, querySelector: () => button });
    if (data.number || !canClose) nodes.set('report-close', null);
    else get('report-close').querySelector = () => form;
    const sessionStorage = { getItem: key => store.get(key), setItem: (key, value) => store.set(key, value), removeItem: key => store.delete(key) };
    vm.runInNewContext(script, {
        document: { querySelector: () => root, getElementById: get }, sessionStorage, window: { innerHeight: 700 }, Intl
    });
    const html = id => get(id).innerHTML.replace(/\s+/g, ' ');
    const click = go => root.click({ target: { closest() { return { dataset: { go }, closest: () => get('report-close') }; } } });
    const field = (id, value) => root[id === 'search' ? 'input' : 'change']({ target: { id, value, checked: value } });
    const submit = () => {
        let prevented = false;
        form.submit({ preventDefault: () => { prevented = true; } });
        return !prevented;
    };
    return {
        click, field, get, html, submit, button, store, view: () => html('report-content'), results: () => html('results'),
        included: () => JSON.parse(form.elements.Included.value), omitted: () => JSON.parse(form.elements.Omitted.value),
        choose: (key, checked) => field('choose-' + key, checked),
        confirm() { form.elements.Confirmed.checked = true; root.change({ target: form.elements.Confirmed }); }
    };
}

const sample = [
    source(314, 25600, { day: '2026-12-01', kind: 'contact' }),
    source(315, 154000, { day: '2026-12-02' }),
    source(318, 77000, { day: '2026-12-05', store: 'Магазин' }),
    source(319, 114400, { no: 'S-0319' }),
    source(320, 6000, { reason: 'Фирма', review: true }),
    source(321, 11000, { reason: 'Фактура', invoice: 'INV-10' })
];

test('sales report without print access does not render print controls or printable papers', () => {
    const p = page(sample, {}, { canPrint: false });
    assert.doesNotMatch(p.view(), /tab:print/);
    p.click('tab:print');
    assert.doesNotMatch(p.view(), /print-controls|print-skip/);
    p.click('print');
    p.click('tab:items');
    assert.match(p.view(), /Стол 319/);
});

test('preselection uses signed document totals, manual exclusions affect all tabs', () => {
    const p = page(sample);
    assert.deepEqual(p.included(), ['d314', 'd315', 'd318', 'd319']);
    assert.match(p.view(), /3 710,00 €/);
    assert.match(p.view(), /3 091,66 €/);
    assert.match(p.view(), /618,34 €/);
    p.choose('d319', false);
    assert.deepEqual(p.omitted(), ['d319']);
    assert.match(p.view(), /2 566,00 €/);
    assert.match(p.view(), /Изключен от служителя/);
    p.click('tab:days');
    assert.doesNotMatch(p.view(), /day:2026-12-14/);
    p.click('tab:items');
    assert.doesNotMatch(p.view(), /Стол 319/);
    p.click('tab:print');
    assert.doesNotMatch(p.view(), /Стол 319/);
    assert.match(p.view(), /print-skip/);
    p.field('appendix', true);
    assert.doesNotMatch(p.view(), /print-skip/);
    p.click('review');
    assert.match(p.view(), /S-0319/);
    p.choose('d319', true);
    assert.deepEqual(p.omitted(), []);
});

test('single sales stay outside the month and their later credits link to the original report', () => {
    const link = { singleNumber: '926', singleDocumentN: 314 };
    const documents = [
        source(314, 120000, { ...link, reason: 'Отчет продажба №926' }),
        source(315, -6000, { ...link, type: 'credit', origin: '314', originN: 314 }),
        source(316, 11000, { reason: 'Фактура', invoice: 'INV-10' })
    ];
    const p = page(documents);
    assert.deepEqual(p.included(), ['d315']);
    p.click('doc:d315');
    assert.match(p.html('report-detail'), /documents\/314\?paper=report/);
    p.click('tab:outside');
    p.field('filter', 'single');
    assert.match(p.results(), /Отчет продажба №926/);
    assert.match(p.results(), /documents\/314\?paper=report/);
    assert.doesNotMatch(p.results(), /№316/);
    p.click('select-filtered');
    assert.deepEqual(p.included(), ['d315']);
    const copy = page(documents, { number: '927', included: ['d315'] });
    copy.click('tab:outside');
    assert.match(copy.view(), /documents\/314\?paper=report/);
});

test('filter dates are inclusive, bulk actions respect date, selection and alphanumeric search', () => {
    const p = page(sample);
    p.field('dateFrom', '2026-12-02');
    p.field('dateTo', '2026-12-05');
    assert.match(p.results(), /2 310,00 €/);
    assert.equal(p.included().length, 4);
    p.click('unselect-filtered');
    assert.deepEqual(p.included(), ['d314', 'd319']);
    assert.match(p.view(), /1 400,00 €/);
    p.field('selection', 'unchecked');
    p.field('search', '№415');
    p.click('select-filtered');
    assert.deepEqual(p.omitted(), ['d318']);
    p.click('clear');
    assert.deepEqual(p.omitted(), ['d318']);
    p.field('search', 's-0319');
    assert.match(p.results(), /Записи 1–1 от 1/);
    p.click('unselect-filtered');
    assert.deepEqual(p.included(), ['d314', 'd315']);
    p.field('dateTo', '2026-12-01');
    p.field('dateFrom', '2026-12-25');
    assert.match(p.results(), /Началната дата/);
    p.click('select-filtered');
    assert.deepEqual(p.included(), ['d314', 'd315']);
});

test('bulk edit spans filtered pages, protected records stay disabled and empty selection cannot close', () => {
    const p = page([...sample, ...Array.from({ length: 19 }, (_, i) => source(i + 1000, 100))]);
    p.field('selection', 'all');
    p.field('store', 'Цех');
    p.click('page:2');
    assert.match(p.results(), /Записи 11–20 от 24/);
    p.click('unselect-filtered');
    assert.deepEqual(p.included(), ['d318']);
    p.click('clear');
    p.field('selection', 'all');
    p.choose('d321', true);
    assert.deepEqual(p.included(), ['d318']);
    p.click('unselect-filtered');
    assert.deepEqual(p.included(), []);
    assert.equal(p.get('close-month').disabled, true);
    p.click('close');
    assert.equal(p.get('report-close').open, undefined);
    p.click('select-filtered');
    assert.equal(p.included().length, 23);
    assert.equal(p.included().includes('d320'), false);
    assert.equal(p.included().includes('d321'), false);
    p.click('tab:print');
    assert.match(p.view(), /Стол 1018/);
});

test('a same-month credit follows its sale and cannot be reselected alone', () => {
    const credit = source(326, -6000, { type: 'credit', requires: ['d319'], originN: 319, origin: 'S-0319' });
    const p = page([...sample, credit]);
    assert.match(p.view(), /3 650,00 €/);
    p.choose('d319', false);
    assert.match(p.view(), /Първо включете Стокова разписка №S-0319/);
    p.choose('d326', true);
    assert.equal(p.included().includes('d326'), false);
    p.choose('d319', true);
    assert.ok(p.included().includes('d326'));
    p.choose('d326', false);
    assert.match(p.view(), /3 710,00 €/);
    p.click('unselect-filtered');
    p.click('select-filtered');
    assert.deepEqual(p.omitted(), []);
    assert.match(p.view(), /3 650,00 €/);
});

test('a deposit by itself, refund, multiple deductions and a previous reported amount are reconciled', () => {
    const p = page([
        source(1, 120000),
        source(2, 36000, { lines: [], type: 'deposit', paymentN: '2' }),
        source(3, -6000, { lines: [], type: 'refund', originalPaymentN: '2', requires: ['d2'] }),
        source(4, -30000, { lines: [], type: 'deduct', originN: 1, paymentN: '2', requires: ['d1', 'd2'] }),
        source(5, -12000, { lines: [], type: 'deduct', originN: 1, paymentN: '7', fromNumber: '11',
            originalDay: '2026-11-05', requires: ['d1'] })
    ]);
    assert.match(p.view(), /1 080,00 €/);
    p.choose('d1', false);
    assert.deepEqual(p.included(), ['d2', 'd3']);
    p.choose('d2', false);
    assert.deepEqual(p.included(), []);
    p.choose('d1', true);
    assert.deepEqual(p.included(), ['d1', 'd5']);
    p.click('doc:d5');
    assert.match(p.html('report-detail'), /Отчет №11/);
    assert.match(p.html('report-detail'), /month=2026-11/);
    p.choose('d2', true);
    p.click('doc:d1');
    assert.match(p.html('report-detail'), /При предаване .*780,00 €/);
    p.click('tab:items');
    assert.match(p.view(), /върнати капара -60,00 €/);
    assert.match(p.view(), /приспаднати капара -420,00 €/);
});

test('only matching version, issuer, actor and period can restore a non-sensitive draft', () => {
    const p = page(sample);
    p.choose('d319', false);
    const store = p.store;
    assert.doesNotMatch(JSON.stringify([...store]), /Ива|Стол|S-0319/);
    assert.deepEqual(page(sample, {}, { store }).omitted(), ['d319']);
    assert.deepEqual(page(sample, { companyN: 5 }, { store }).omitted(), []);
    assert.deepEqual(page(sample, { month: '2026-11' }, { store }).omitted(), []);
    assert.deepEqual(page(sample, {}, { store, actor: 'different' }).omitted(), []);
    const updated = page(sample, { version: 'v2' }, { store });
    assert.deepEqual(updated.omitted(), []);
    assert.match(updated.view(), /Предишните изключвания не са приложени/);
    updated.click('close');
    assert.match(updated.html('review'), /Прегледайте отметките отново/);
    assert.deepEqual(page(sample, { version: 'v2', omitted: ['d315', 'd321'] }, { store, error: true }).omitted(), ['d315']);
    assert.deepEqual(page(sample, { version: 'v2' }, { store }).omitted(), ['d315']);
});

test('a refund from an earlier month can stand alone without an empty editable counter', () => {
    const p = page([source(2, -12000, { lines: [], type: 'refund', fromNumber: '11', originalPaymentN: '1' })]);
    assert.deepEqual(p.included(), ['d2']);
    assert.match(p.view(), /Автоматични записи · 1/);
    assert.match(p.view(), /-120,00 €/);
    assert.doesNotMatch(p.view(), /0 от 0|Отметни по филтъра/);
    assert.equal(p.get('close-month').disabled, false);
});

const reviewed = [
    source(1, 12000),
    ...[[5, 0, -3000], [6, -10000], [7, 10000], [8, -2000]].map(([id, gross, paid = gross]) =>
        source(id, gross, { key: 'p' + id, lines: [], order: 19, type: gross ? 'refund' : 'prior', paid,
            paymentN: String(id), originalPaymentN: '4', originalDay: '2026-11-29', fromNumber: '11' }))
];

test('reviewed corrections show the old difference separately and resist manual and bulk omission', () => {
    const mandatory = ['p5', 'p6', 'p7', 'p8'];
    const p = page(reviewed, { omitted: mandatory });
    assert.deepEqual(p.omitted(), []);
    assert.match(p.view(), /Корекция за минал период №5.*Уредена отделно · -30,00 €/);
    assert.match(p.view(), /Върнато капаро №6/);
    assert.match(p.view(), /Отмяна на връщане №7/);
    assert.doesNotMatch(p.view(), /id="choose-p/);
    p.click('doc:p5');
    assert.match(p.html('report-detail'), /Разлика за минал период .*?-30,00 €.*без промяна на текущата сума/);
    assert.match(p.html('report-detail'), /Отчет №11.*По плащане №4.*month=2026-11/);
    for (const key of mandatory) p.choose(key, false);
    assert.deepEqual(p.included(), ['d1', ...mandatory]);
    p.click('unselect-filtered');
    assert.deepEqual(p.omitted(), ['d1']);
    assert.deepEqual(p.included(), mandatory);
    p.click('close');
    assert.match(p.html('review'), /Автоматични записи · 4/);
    assert.match(p.html('review'), /-20,00 €/);
});

test('draft and closed print net the reversed refund and never subtract the earlier error again', () => {
    const draft = page(reviewed);
    const closed = page(reviewed, { number: '12', included: draft.included() });
    for (const p of [draft, closed]) {
        p.click('tab:print');
        const view = p.view();
        const papers = view.slice(view.indexOf('<article'));
        assert.match(papers, /Върнати капара · -20,00 €/);
        assert.match(papers, /върнати капара -20,00 €.*Общо 100,00 €/);
        assert.doesNotMatch(papers, /-30,00 €/);
    }
});

test('only a positive net refund is labelled as a reversal in the item breakdown and print', () => {
    const p = page(reviewed.filter(d => d.key === 'p7' || d.key === 'p8'));
    p.click('tab:items');
    assert.match(p.view(), /отменени връщания 80,00 €/);
    p.click('tab:print');
    assert.match(p.view(), /Отменени връщания · 80,00 €/);
    assert.doesNotMatch(p.view(), /върнати капара/i);

    const old = page([source(2, 36000, { lines: [], type: 'deposit', paymentN: '2' })],
        { number: '11', included: ['d2'] });
    old.click('tab:print');
    assert.match(old.view(), /Получени капара · 360,00 € &nbsp; Върнати капара · 0,00 €/);
});

test('one explicit review is required, cancel resets it, repeated submit cannot issue twice', () => {
    const p = page(sample);
    p.choose('d318', false);
    assert.equal(p.submit(), false);
    p.click('close');
    assert.equal(p.get('report-close').open, true);
    assert.match(p.html('review'), /Ръчно изключени документи · 1/);
    assert.match(p.html('review'), /2 940,00 €/);
    assert.match(p.html('review'), /Изключен от служителя/);
    assert.equal(p.submit(), false);
    p.confirm();
    assert.equal(p.button.disabled, false);
    p.click('dismiss');
    p.click('close');
    assert.equal(p.submit(), false);
    p.confirm();
    assert.equal(p.submit(), true);
    assert.equal(p.submit(), false);
});

test('closed view is frozen, blocks edits and ignores saved draft', () => {
    const p = page(sample);
    p.choose('d319', false);
    const saved = page(sample, { number: '11', author: 'Анна', created: '2026-12-31',
        included: ['d314', 'd315', 'd319'], omitted: ['d318'] }, { store: p.store });
    assert.match(saved.view(), /2 940,00 €/);
    assert.match(saved.view(), /Изборът е заключен/);
    assert.doesNotMatch(saved.view(), /Отметни по филтъра/);
    const before = saved.view();
    saved.choose('d318', true);
    saved.click('unselect-filtered');
    assert.equal(saved.view(), before);
    saved.click('tab:print');
    assert.match(saved.view(), /Отчет №11/);
    assert.match(saved.view(), /Анна/);
    assert.match(saved.view(), /Стол 319/);
    assert.doesNotMatch(saved.view(), /Стол 318/);
    assert.equal(p.store.size, 0);
});

test('VAT rates, price adjustments, returned goods, service amounts and variants keep their own effects', () => {
    const sale = source(22, 12000);
    const zero = source(23, 4000, { net: 4000, vat: 0 });
    Object.assign(zero.lines[0], { service: true, rate: 0, net: 4000, vat: 0 });
    const credit = source(24, -1200, { type: 'credit' });
    Object.assign(credit.lines[0], { productN: 22, variantN: 22, qty: 0 });
    const returned = source(25, -3000, { type: 'return' });
    Object.assign(returned.lines[0], { productN: 22, variantN: 44, qty: -1 });
    const p = page([sale, zero, credit, returned], {}, { canClose: false });
    p.click('tab:items');
    assert.match(p.view(), /3 позиции · 0 бр. стоки/);
    assert.match(p.view(), /Корекция -12,00 €/);
    p.click('item:0');
    assert.match(p.html('report-detail'), /Само цена/);
    p.click('doc:d22');
    assert.match(p.html('report-detail'), /documents\/22/);
    p.click('back');
    assert.match(p.html('report-detail'), /Само цена/);
    p.click('tab:print');
    assert.match(p.view(), />0%<\/td>/);
    assert.match(p.view(), />20%<\/td>/);
    assert.match(p.view(), /118,00 €/);
});

test('customer, SKU, source number, store, exception, invoice and print details are escaped', () => {
    const malicious = '<img src=x onerror=alert(1)>';
    const sale = source(1, 12000, { no: malicious, buyer: malicious, store: malicious, key: 'd:1' });
    Object.assign(sale.lines[0], { sku: malicious, name: malicious, variant: malicious });
    const p = page([sale, source(2, 5500, { reason: malicious, invoice: malicious, review: true })], { company: malicious });
    const safe = html => { assert.doesNotMatch(html, /<img src=x/); assert.match(html, /&lt;img src=x/); };
    safe(p.view());
    p.click('doc:d:1');
    safe(p.html('report-detail'));
    p.click('doc:d2');
    safe(p.html('report-detail'));
    p.click('tab:outside');
    safe(p.view());
    p.click('tab:items');
    safe(p.view());
    p.click('tab:print');
    safe(p.view());
    p.click('close');
    safe(p.html('review'));
});
