const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const vm = require('node:vm');
const source = fs.readFileSync(require.resolve('../../Algara.Web/wwwroot/js/store-site-access.js'), 'utf8');

function member(id, version, savedValue, justSaved = false) {
    const row = {
        id: 'svRow-' + id, action: '/Account/SiteOrderAccess/1', matches: s => s === '.svRow',
        button: {}, saved: { hidden: !justSaved }, unsaved: { hidden: true },
        querySelector(s) { return { button: this.button, '[data-saved]': this.saved, '[data-unsaved]': this.unsaved }[s]; }
    };
    row.elements = {
        UserN: { value: id }, ExpectedVersion: { value: version }, __RequestVerificationToken: { value: 'sample' },
        ViewAll: {
            form: row, name: 'ViewAll', value: savedValue,
            get selectedOptions() { return [{ defaultSelected: this.value === savedValue }]; },
            focus() { this.focused = true; }
        }
    };
    return row;
}

function sitePage() {
    const handlers = {}, requests = [], alert = { hidden: true }, conflict = { hidden: true };
    function access(rows) {
        return {
            rows, dataset: { site: '1' }, querySelector() { return null; },
            replaceWith(node) { visible = node; }
        };
    }
    let visible = access([member('10', 'a', 'false'), member('20', 'b', 'true')]);
    const root = {
        addEventListener(type, handler) { handlers[type] = handler; }, setAttribute() {},
        querySelector(s) { return { '.svAccess': visible, '[data-site-alert]': alert, '[data-site-conflict]': conflict }[s]; },
        querySelectorAll(s) { return s === '.svRow' ? visible.rows : visible.rows.map(row => row.elements.ViewAll); }
    };
    const env = {
        document: {
            documentElement: { lang: 'bg' }, querySelector: () => root,
            getElementById: id => visible.rows.find(row => row.id === id),
            addEventListener(type, handler) { handlers[type] = handler; }
        },
        URL, location: { href: 'https://example.test/Account/SiteOrderAccess?siteN=1' },
        DOMParser: class {
            parseFromString(rows) {
                const view = access(rows);
                return { documentElement: { lang: 'bg' }, querySelector: () => view };
            }
        },
        FormData: class extends Map {
            constructor(form) {
                super();
                for (const [name, field] of Object.entries(form.elements)) if (!field.disabled) this.set(name, field.value);
            }
        },
        fetch: (url, options) => new Promise(resolve => requests.push({ url, options, resolve }))
    };
    env.window = env;
    vm.runInNewContext(source, env);
    return {
        requests, alert, conflict, get rows() { return visible.rows; },
        change(index, value) {
            const field = visible.rows[index].elements.ViewAll;
            field.value = value;
            handlers.change({ target: field });
        },
        submit(index) { return handlers.submit({ target: visible.rows[index], preventDefault() {} }); }
    };
}

test('saving only the selected site member posts its CSRF token and row version and keeps other drafts', async () => {
    const page = sitePage();
    assert.ok(page.rows.every(row => row.button.disabled));
    page.change(0, 'true');
    page.change(1, 'false');
    assert.ok(page.rows.every(row => !row.button.disabled && !row.unsaved.hidden));
    const write = page.submit(0);
    await page.submit(0);
    assert.equal(page.requests.length, 1);
    const { url, options, resolve } = page.requests[0];
    assert.equal(url.pathname, '/Account/SiteOrderAccess/1');
    assert.equal(options.method, 'POST');
    assert.equal(options.mode, 'same-origin');
    assert.deepEqual(Object.fromEntries(options.body), {
        UserN: '10', ExpectedVersion: 'a', ViewAll: 'true', __RequestVerificationToken: 'sample'
    });
    resolve({ ok: true, text: () => [member('10', 'c', 'true', true), member('20', 'b', 'true')] });
    await write;
    assert.equal(page.alert.hidden, true);
    assert.equal(page.rows[0].saved.hidden, false);
    assert.equal(page.rows[0].elements.ViewAll.focused, true);
    assert.equal(page.rows[0].button.disabled, true);
    assert.equal(page.rows[1].elements.ViewAll.value, 'false');
    assert.equal(page.rows[1].unsaved.hidden, false);
    page.change(1, 'true');
    assert.equal(page.rows[1].button.disabled, true);
    assert.equal(page.rows[1].unsaved.hidden, true);
});

test('a replaced membership never inherits the previous unsaved grant', async () => {
    const page = sitePage();
    page.change(0, 'true');
    page.change(1, 'false');
    const write = page.submit(1);
    page.requests[0].resolve({ ok: true, text: () => [member('10', 'new', 'false'), member('20', 'd', 'false', true)] });
    await write;
    assert.equal(page.alert.hidden, true);
    assert.equal(page.rows[0].elements.ViewAll.value, 'false');
    assert.equal(page.conflict.hidden, false);
    assert.equal(page.rows[0].button.disabled, true);
});

test('an uncertain response neither retries the write nor marks it saved', async () => {
    const page = sitePage();
    page.change(0, 'true');
    const write = page.submit(0);
    page.requests[0].resolve({ ok: false });
    await write;
    assert.equal(page.requests.length, 1);
    assert.equal(page.alert.hidden, false);
    assert.equal(page.rows[0].saved.hidden, true);
    assert.equal(page.rows[0].button.disabled, false);
});
