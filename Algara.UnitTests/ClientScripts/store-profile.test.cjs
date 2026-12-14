const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const vm = require('node:vm');
const source = fs.readFileSync(require.resolve('../../Algara.Web/wwwroot/js/store-profile.js'), 'utf8');

function page(stored) {
    const element = () => ({
        events: {}, attrs: {}, hidden: true,
        setAttribute(k, v) { this.attrs[k] = v; },
        getAttribute(k) { return this.attrs[k]; },
        removeAttribute(k) { delete this.attrs[k]; },
        addEventListener(k, handler) { this.events[k] = handler; },
        querySelectorAll: () => []
    });
    let timer;
    const calls = [];
    const menu = element(), photos = element(), field = element(), form = element(), scope = element();
    const results = element(), root = element(), language = {}, footer = {};
    photos.setAttribute('aria-checked', 'true');
    menu.focus = () => { menu.focused = true; };
    form.action = '/Account/Profile';
    form.elements = { orderFilter: { value: 'active' }, orderSearch: field };
    form.requestSubmit = () => { form.events.submit(); form.submitted = true; };
    root.classList = { toggle: (k, v) => { root[k] = v; } };
    root.querySelector = s => ({
        '.prMobile': menu, '.prPhotos': photos, '#prSearchForm': form,
        '#orderScope': scope, '#prResults': results
    })[s];
    results.replaceWith = node => { root.replace = node; };
    const env = {
        document: {
            querySelector: s => s === '.prAccount' ? root : null,
            querySelectorAll: s => s === '.algara-language-selector input[name="returnUrl"]' ? [language, footer] : []
        },
        sessionStorage: {
            getItem() { if (stored === 'disabled') throw Error(); return stored; },
            setItem(k, v) { if (stored === 'disabled') throw Error(); root.stored = v; }
        },
        history: { replaceState: (state, title, url) => { root.url = url; } },
        location: { href: 'https://example.test/Account/Profile?orderPage=2' },
        AbortController, URL, URLSearchParams,
        FormData: class {
            constructor(f) { return { orderSearch: field.value, orderFilter: f.elements.orderFilter.value, orderScope: '3' }; }
        },
        DOMParser: class {
            parseFromString(html) { return { getElementById: () => html }; }
        },
        algaraClientTime: { render: next => { next.rendered = true; } },
        fetch: (url, options) => new Promise(resolve => calls.push({ url, options, resolve })),
        addEventListener() {},
        setTimeout: fn => { timer = fn; }, clearTimeout: () => { timer = null; }
    };
    env.window = env;
    vm.runInNewContext(source, env);
    const input = value => { field.value = value; field.events.input({}); };
    return { photos, root, menu, form, scope, calls, language, footer, input, element, run: () => timer?.() };
}

test('photos default on, can be hidden for the tab and work when storage is disabled', () => {
    for (const storage of [null, 'disabled']) {
        const { root, photos } = page(storage);
        assert.equal(photos.hidden, false);
        assert.equal(root.prPlain, false);
        photos.events.click();
        assert.equal(root.prPlain, true);
        assert.equal(photos.attrs['aria-checked'], 'false');
        if (!storage) assert.equal(page(root.stored).root.prPlain, true);
        photos.events.click();
        assert.equal(root.prPlain, false);
    }
});

test('missing photos expose their own fallback and leave unrelated images alone', () => {
    const { root } = page();
    const nextElementSibling = { hidden: true, classList: { contains: cls => cls === 'prNoPhoto' } };
    const image = { matches: cls => cls === 'img.prThumb', nextElementSibling };
    root.events.error({ target: { matches: () => false, nextElementSibling } });
    assert.equal(nextElementSibling.hidden, true);
    root.events.error({ target: image });
    assert.equal(image.hidden, true);
    assert.equal(nextElementSibling.hidden, false);
});

test('mobile menu closes with Escape and restores focus', () => {
    const { menu, root } = page();
    assert.equal(menu.hidden, false);
    menu.events.click();
    assert.equal(menu.attrs['aria-expanded'], 'true');
    root.events.keydown({ key: 'Escape' });
    assert.equal(menu.attrs['aria-expanded'], 'false');
    assert.equal(menu.focused, true);
});

test('only latest search updates results, dates, history and language return URL', async () => {
    const { root, language, footer, calls, input, run, element } = page();
    input('О');
    input('Ор');
    const first = run();
    input('Орион & №4');
    const second = run();
    assert.equal(calls.length, 2);
    assert.equal(calls[0].options.signal.aborted, true);
    assert.equal(calls[1].options.headers['X-Profile-Orders'], '1');
    const next = element();
    calls[1].resolve({ ok: true, text: async () => next });
    await second;
    calls[0].resolve({ ok: true, text: async () => element() });
    await first;
    assert.equal(root.replace, next);
    assert.equal(next.rendered, true);
    assert.deepEqual(Object.fromEntries(root.url.searchParams), {
        orderFilter: 'active', orderScope: '3', orderSearch: 'Орион & №4'
    });
    assert.equal(language.value, '/Account/Profile' + root.url.search);
    assert.equal(footer.value, language.value);
});

test('site change cancels pending search, resets filter and submits the form', () => {
    const { input, scope, form, run, calls } = page();
    input('table');
    scope.events.change();
    run();
    assert.equal(calls.length, 0);
    assert.equal(form.elements.orderFilter.value, 'all');
    assert.equal(form.submitted, true);
});

test('a session redirect uses the normal page without injecting its contents', async () => {
    const { root, calls, input, run, form } = page();
    input('chair');
    const request = run();
    calls[0].resolve({ ok: true, redirected: true });
    await request;
    assert.equal(form.submitted, true);
    assert.equal(root.replace, undefined);
});
