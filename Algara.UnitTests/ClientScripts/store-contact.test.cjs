const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const vm = require('node:vm');
const script = fs.readFileSync(require.resolve('../../Algara.Web/wwwroot/js/store-contact.js'), 'utf8');

function page({ inbox = false, search = '', result = 202 } = {}) {
    const nodes = {};
    const get = name => nodes[name] ??= {
        events: {}, dataset: {}, hidden: false,
        addEventListener(key, fn) { this.events[key] = fn; },
        querySelector: get, querySelectorAll: () => [],
        focus() {},
        click() { return this.events.click({ preventDefault() {} }); }
    };
    get('ixWrite').href = 'mailto:public@example.test';
    get('ixDialog').showModal = () => { get('ixDialog').open = true; };
    get('ixFailure').querySelector = () => ({ dataset: { error: 'failed', limit: 'limited' } });
    get('ixForm').elements = {
        Topic: { selectedOptions: [{ textContent: 'Доставка' }], focus() {} },
        ReplyEmail: { value: 'customer@example.test' },
        Message: Object.assign(get('message'), {
            value: ' <b>Тест</b> &bcc=other@example.test ',
            dataset: { invalid: 'blank' },
            setCustomValidity(text) { this.warning = text; },
            reportValidity() {}
        })
    };
    get('ixForm').reset = () => { get('ixForm').cleared = true; };
    const calls = [];
    vm.runInNewContext(script, {
        document: {
            getElementById: name => name === (inbox ? 'ixMail' : 'ixSend') ? null : get(name)
        },
        location: { search }, URLSearchParams, AbortSignal,
        FormData: class {},
        fetch: async (url, options) => {
            calls.push(options.method);
            return { status: result, json: async () => ({ queued: result === 202 }) };
        }
    });
    const preview = () => get('ixForm').events.submit({ preventDefault() {} });
    return { get, calls, preview };
}

test('order help opens an unsent order enquiry, unknown topics stay closed', () => {
    const { get, calls } = page({ search: '?topic=order' });
    assert.equal(get('ixDialog').open, true);
    assert.equal(get('ixForm').elements.Topic.value, 'order');
    assert.deepEqual(calls, []);
    assert.ok(!page({ search: '?topic=unknown' }).get('ixDialog').open);
});

test('delivery draft is editable and mailto parameters stay inside the body', () => {
    const { get, preview, calls } = page({ search: '?topic=delivery' });
    assert.equal(get('ixDialog').open, true);
    assert.equal(get('ixForm').elements.Topic.value, 'delivery');
    preview();
    const url = new URL(get('ixMail').href);
    assert.equal(url.pathname, 'public@example.test');
    assert.equal(url.searchParams.get('subject'), 'Доставка');
    assert.equal(url.searchParams.has('bcc'), false);
    assert.match(url.searchParams.get('body'), /<b>Тест<\/b> &bcc=other/);
    assert.equal(get('p').textContent, get('message').value.trim());
    get('ixEdit').click();
    assert.equal(get('ixFields').hidden, false);
    assert.match(get('message').value, /Тест/);
    assert.equal(calls.length, 0);
});

test('a whitespace-only message cannot proceed to review', () => {
    const { get, preview } = page();
    get('ixWrite').click();
    get('message').value = ' \n ';
    preview();
    assert.equal(get('message').warning, 'blank');
    assert.equal(get('ixConfirm').hidden, true);
});

test('only explicit confirmation queues a message, even on a double click', async () => {
    const { get, preview, calls } = page({ inbox: true });
    get('ixWrite').click();
    preview();
    assert.equal(calls.length, 0);
    await Promise.all([get('ixSend').click(), get('ixSend').click()]);
    assert.deepEqual(calls, ['POST']);
    assert.equal(get('ixForm').cleared, true);
    assert.equal(get('ixQueued').hidden, false);
});

for (const status of [400, 429, 500]) {
    test('HTTP ' + status + ' retains the draft and never shows success', async () => {
        const { get, preview } = page({ inbox: true, result: status });
        get('ixWrite').click();
        preview();
        await get('ixSend').click();
        assert.equal(get('ixQueued').hidden, true);
        assert.equal(get('ixFailure').hidden, false);
        assert.equal(get('ixForm').cleared, undefined);
        assert.equal(get('ixEdit').disabled, false);
    });
}
