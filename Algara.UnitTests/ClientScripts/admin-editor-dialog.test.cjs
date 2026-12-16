const test = require('node:test');
const assert = require('node:assert/strict');
const { readFileSync } = require('node:fs');
const { runInNewContext } = require('node:vm');
const source = readFileSync(require.resolve('../../Algara.Web/wwwroot/js/admin-editor-dialog.js'), 'utf8');

function fixture(onInquiryList = false) {
    const control = attrs => ({
        dataset: {}, listeners: {},
        addEventListener(type, handler) { this.listeners[type] = handler; },
        querySelector() { return null; },
        closest() { return null; },
        hasAttribute(key) { return this[key] !== undefined; },
        setAttribute(key, value) { this[key] = value; },
        removeAttribute(key) { delete this[key]; },
        focus() { document.activeElement = this; },
        scrollIntoView() {},
        ...attrs
    });
    const stack = [], requests = [], redirects = [];
    const content = control({ replaceChildren(root) { this.root = root; } });
    const status = control(), heading = control(), back = control();
    const dialog = control({
        querySelector(selector) {
            return { '.admin-editor-content': content, '.admin-editor-status': status,
                '#admin-editor-heading': heading, '[data-admin-back]': back }[selector];
        },
        contains(target) { return !!target.inside; },
        showModal() { this.open = true; }, close() { this.open = false; }
    });
    const document = control({
        querySelector: key => key === '[data-inquiry-list]' ? onInquiryList : dialog,
        importNode: node => node,
        dispatchEvent(event) { stack.push(event.detail); }
    });
    const location = { origin: 'https://test.local', assign(url) { redirects.push(url); }, reload() { redirects.push('reload'); } };
    const fetch = (href, options) => new Promise(resolve => requests.push({
        href, ...options, respond: resolve, render(page) { resolve({ ok: true, text: () => page }); }, fail() { resolve({ ok: false }); }
    }));
    runInNewContext(source, {
        document, location, fetch, AbortController, URL, URLSearchParams, setTimeout, clearTimeout,
        FormData: class { constructor(form, button) { return [['Token', form.token], ['Submit', button.value]]; } },
        DOMParser: class { parseFromString(name) {
            const root = control({ dataset: { adminEditor: name }, querySelectorAll: () => [] });
            return { querySelector: () => root };
        } },
        CustomEvent: class { constructor(type, options) { this.detail = options.detail; } }
    });
    const click = (target, extra = {}) => {
        let intercepted = false;
        document.listeners.click({ target, preventDefault() { intercepted = true; }, ...extra });
        return intercepted;
    };
    const open = (path, extra) => {
        const link = control({
            origin: location.origin, href: location.origin + path, textContent: path, dataset: { adminOpen: 'wide' },
            closest(key) { return key === 'a[data-admin-open]' ? link : null; }
        });
        link.focus();
        return click(link, extra);
    };
    const cancel = () => dialog.listeners.cancel({ preventDefault() {} });
    return { open, click, cancel, document, dialog, requests, stack, redirects, content, status, heading, back };
}

const tick = () => new Promise(resolve => setImmediate(resolve));

async function submitInquiry(ui, command, response) {
    const action = 'https://test.local/admin/inquiries/9';
    const complete = command === 'Complete';
    const request = ui.dialog.listeners.submit({
        target: { method: 'post', action, token: 'csrf', matches: query => query === 'form[data-offer-form]' },
        submitter: { value: command, hasAttribute: key => complete && key === 'formaction', formAction: action + '/complete' },
        preventDefault() {}
    });
    const post = ui.requests.at(-1);
    assert.equal(post.headers['X-Algara-Editor'], 'inquiry');
    assert.equal(post.href, complete ? action + '/complete' : action);
    assert.equal(post.body.toString(), 'Token=csrf&Submit=' + command);
    post.respond(response);
    await request;
}

test('validation and acceptance keep the inquiry in the same dialog', async () => {
    const ui = fixture(true);
    ui.open('/admin/inquiries/9');
    ui.requests[0].render('Inquiry');
    await tick();
    ui.dialog.scrollTop = 407;
    await submitInquiry(ui, 'Offer', { status: 409, ok: false, text: () => 'Draft with errors' });
    assert.equal(ui.dialog.scrollTop, 407);
    assert.equal(ui.heading.textContent, 'Draft with errors');
    await submitInquiry(ui, 'Complete', { status: 200, ok: true, text: () => 'Accepted' });
    assert.equal(ui.heading.textContent, 'Accepted');
    assert.equal(ui.back.hidden, true);
    assert.deepEqual(ui.redirects, []);
});

for (const list of [true, false]) {
    test('a saved offer returns to the ' + (list ? 'filtered list' : 'inbox from the dashboard'), async () => {
        const ui = fixture(list);
        ui.open('/admin/inquiries/9');
        ui.requests[0].render('Inquiry');
        await tick();
        await submitInquiry(ui, 'Offer', { status: 204, ok: true, headers: { get: key => key === 'Location' && '/admin/inquiries' } });
        assert.deepEqual(ui.redirects, [list ? 'reload' : '/admin/inquiries']);
    });
}

test('a staff save keeps the editor on validation errors and navigates to the order only after success', async () => {
    const ui = fixture(true);
    ui.open('/admin/orders/create');
    ui.requests[0].render('Create');
    await tick();
    const save = () => ui.dialog.listeners.submit({
        target: { method: 'post', action: 'https://test.local/admin/orders/create', token: 'csrf',
            matches: selector => selector === 'form[data-staff-editor]' },
        submitter: { value: 'submit', hasAttribute: key => key === 'data-admin-refresh' },
        preventDefault() {}
    });
    const first = save();
    assert.equal(ui.requests[1].headers['X-Algara-Editor'], 'staff-order');
    ui.requests[1].render('Check your order');
    await first;
    assert.equal(ui.dialog.open, true);
    assert.equal(ui.heading.textContent, 'Check your order');
    assert.deepEqual(ui.redirects, []);
    const second = save();
    ui.requests[2].respond({ status: 204, ok: true, headers: { get: key => key === 'Location' && '/admin/orders/31' } });
    await second;
    assert.deepEqual(ui.redirects, ['/admin/orders/31']);
});

test('nested editor restores the original unsaved parent and closes without stale handlers', async () => {
    const ui = fixture();
    assert.ok(!ui.open('/orders/10', { ctrlKey: true }));
    assert.ok(ui.open('/orders/10'));
    ui.requests[0].render('Поръчка 10');
    await tick();
    const parent = ui.content.root;
    parent.unsaved = 'change';
    ui.dialog.scrollTop = 73;
    ui.open('/orders/10/edit');
    assert.equal(ui.content.root, parent);
    assert.equal(ui.heading.textContent, 'Поръчка 10');
    assert.equal(ui.status.textContent, '');
    ui.requests[1].render('Редакция');
    await tick();
    assert.equal(ui.back.hidden, false);
    assert.equal(ui.heading.textContent, 'Редакция');
    assert.notEqual(ui.content.root, parent);
    ui.cancel();
    assert.equal(ui.dialog.scrollTop, 73);
    assert.equal(ui.content.root, parent);
    assert.equal(ui.content.root.unsaved, 'change');
    assert.equal(ui.stack[1].signal.aborted, true);
    assert.equal(ui.stack[0].signal.aborted, false);
    ui.cancel();
    assert.equal(ui.stack[0].signal.aborted, true);
    assert.equal(ui.dialog.open, false);
});

test('closing a pending editor ignores its late response and GET errors fall back to the original page', async () => {
    const ui = fixture();
    ui.open('/a');
    assert.ok(!ui.dialog.open);
    ui.document.listeners.keydown({ key: 'Escape', preventDefault() {} });
    ui.requests[0].render('A');
    await tick();
    assert.equal(ui.stack.length, 0);
    assert.deepEqual(ui.redirects, []);
    ui.open('/b');
    ui.requests[1].fail();
    await tick();
    assert.deepEqual(ui.redirects, ['https://test.local/b']);
});

test('only the final click opens a complete editor, without a temporary title or loading panel', async () => {
    const ui = fixture();
    ui.open('/products/1');
    ui.open('/products/2');
    assert.ok(ui.requests[0].signal.aborted);
    assert.ok(!ui.dialog.open);
    assert.ok(!ui.status.textContent);
    assert.ok(!ui.heading.textContent);
    ui.requests[1].render('Second product');
    await tick();
    assert.equal(ui.dialog.open, true);
    assert.equal(ui.status.textContent, '');
    ui.requests[0].render('First product');
    await tick();
    assert.equal(ui.heading.textContent, 'Second product');
    assert.equal(ui.stack.length, 1);
    assert.equal(ui.back.hidden, true);
});

test('only tagged preview submissions update the editor and no failed POST is retried', async () => {
    const ui = fixture();
    ui.open('/draft');
    ui.requests[0].render('Draft');
    await tick();
    const events = [];
    function submit(refresh) {
        return ui.dialog.listeners.submit({
            target: { method: 'post', action: 'https://test.local/draft', token: 'csrf' },
            submitter: { value: 'preview', hasAttribute: key => refresh && key === 'data-admin-refresh' },
            preventDefault() { events.push('blocked'); }
        });
    }
    await submit(false);
    assert.equal(events.length, 0);
    const preview = submit(true);
    assert.equal(ui.requests[1].body.toString(), 'Token=csrf&Submit=preview');
    ui.requests[1].render('Preview');
    await preview;
    assert.equal(ui.heading.textContent, 'Preview');
    assert.equal(ui.stack[0].signal.aborted, true);
    const retry = submit(true);
    ui.requests[2].fail();
    await retry;
    assert.match(ui.status.textContent, /Неуспешно/);
    assert.equal(ui.content.inert, false);
    assert.equal(ui.requests.length, 3);
    assert.deepEqual(ui.redirects, []);
});
