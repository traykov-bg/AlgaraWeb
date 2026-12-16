const assert = require('node:assert/strict');
const test = require('node:test');
const { readFileSync } = require('node:fs');
const { runInNewContext } = require('node:vm');
const source = readFileSync(require.resolve('../../Algara.Web/wwwroot/js/schedule-board.js'), 'utf8');

function openCalendar() {
    let timer, url, busy;
    const listeners = {};
    const responses = [];
    const rendered = {};
    const search = {
        form: { action: 'https://test.local/admin/schedule#backlog' },
        addEventListener(type, handler) { listeners[type] = handler; }
    };
    const queue = {
        setAttribute(name, state) { busy = state; },
        removeAttribute() { busy = null; },
        replaceChildren(...items) { rendered.rows = items; }
    };
    const board = {
        querySelector(key) {
            if (key === '#backlog-search') return search;
            if (key === '[data-schedule-results]') return queue;
            return { replaceWith(node) { rendered[key] = node; } };
        },
        addEventListener(type, handler) { listeners[type] = handler; }
    };
    runInNewContext(source, {
        document: { querySelector: () => board },
        URL, URLSearchParams, AbortController,
        setTimeout(callback) { timer = callback; }, clearTimeout() {},
        history: { replaceState(_state, _title, value) { url = new URL(value); } },
        FormData: class {
            constructor() { return [['date', '2026-12-24'], ['pending', 'true'], ['mode', 'month'], ['q', search.value]]; }
        },
        DOMParser: class {
            parseFromString(text) {
                return { querySelector: key => key === '[data-schedule-results]' ? { childNodes: [text] } : text };
            }
        },
        fetch: () => new Promise(resolve => responses.push(value => resolve({ ok: true, text: () => value })))
    });
    return {
        listeners, rendered, responses,
        find(value) { search.value = value; listeners.input({}); return timer(); },
        busy: () => busy, url: () => url
    };
}

test('calendar date changes submit only a valid and complete date', () => {
    const { listeners } = openCalendar();
    let submitted = 0;
    const form = { requestSubmit() { submitted++; } };
    listeners.change({ target: { id: 'calendar-date', value: '', form } });
    listeners.change({ target: { id: 'calendar-date', value: '9999-12-31', checkValidity: () => false, form } });
    assert.equal(submitted, 0);
    listeners.change({ target: { id: 'calendar-date', value: '2026-12-17', checkValidity: () => true, form } });
    assert.equal(submitted, 1);
});

test('live search preserves the selected day and pending queue and updates calendar links only for the last response', async () => {
    const ui = openCalendar();
    const first = ui.find('С');
    const last = ui.find('София');
    ui.responses[1]('latest');
    await last;
    ui.responses[0]('stale');
    await first;
    assert.equal(ui.busy(), null);
    assert.deepEqual(ui.rendered.rows, ['latest']);
    assert.equal(ui.rendered['.schedule-tabs'], 'latest');
    assert.equal(ui.rendered['[aria-labelledby="calendar-title"]'], 'latest');
    assert.equal(ui.url().searchParams.get('date'), '2026-12-24');
    assert.equal(ui.url().searchParams.get('mode'), 'month');
    assert.equal(ui.url().searchParams.get('pending'), 'true');
    assert.equal(ui.url().searchParams.get('q'), 'София');
});
