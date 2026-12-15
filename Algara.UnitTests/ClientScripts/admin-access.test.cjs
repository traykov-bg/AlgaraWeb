const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
const test = require('node:test');

const source = fs.readFileSync(path.join(__dirname, '../../Algara.Web/wwwroot/js/admin-access.js'), 'utf8');

function openEditor({ preview = false, builtIn = false, native = true, errors = false } = {}) {
    const inputs = new Map(), groups = [], events = {};
    let focus, modal = false, destination;
    const field = id => ({ focus() { focus = id; } });
    const search = {
        ...field('search'), value: '', parentElement: { hidden: true },
        addEventListener(name, callback) { events[name] = callback; }
    };
    const reset = { hidden: true, addEventListener(name, callback) { events[name] = callback; } };
    const note = {}, count = {}, noMatches = { hidden: true };
    const elements = {
        '[data-role-close]': { ...field('close'), href: '/admin/access' },
        '[data-role-search]': search,
        '[data-role-help]': { hidden: true },
        '[data-role-note]': note,
        '[data-role-count]': count,
        '[data-role-defaults]': preview ? null : reset,
        '.access-empty': noMatches,
        '.validation-summary-errors': errors ? field('errors') : null,
        '#NewRoleName': preview || builtIn ? null : field('name')
    };
    const editor = {
        removeAttribute(name) { assert.equal(name, 'open'); },
        showModal: native ? () => { modal = true; } : undefined,
        querySelector(selector) { return elements[selector]; },
        querySelectorAll(selector) { assert.equal(selector, 'fieldset'); return groups; },
        addEventListener(name, callback) { events[name] = callback; }
    };
    function group(name, rows) {
        const labels = rows.map(([value, title, requires = '', restricted = false]) => {
            const checked = preview || (builtIn && value === 'Orders.View');
            const input = {
                value, checked, defaultChecked: checked, disabled: preview || restricted,
                dataset: { requires, default: checked ? 'yes' : undefined }
            };
            const label = {
                querySelector(selector) { return selector === 'input' ? input : { firstChild: { textContent: title } }; }
            };
            inputs.set(value, { input, label });
            return label;
        });
        groups.push({
            querySelector() { return { textContent: name }; },
            querySelectorAll() { return labels; }
        });
    }
    group('Поръчки', [['Orders.View', 'Преглед']]);
    group('Плащания', [['Payments.View', 'Преглед', 'Orders.View'], ['Payments.Record', 'Отчитане', 'Payments.View']]);
    group('Продукти', [
        ['Products.View', 'Преглед'],
        ['Products.ChangePrice', 'Промяна на цени', 'Products.View'],
        ['Products.Create', 'Създаване', 'Products.View Products.ChangePrice']
    ]);
    group('Достъп', [['Access.ManagePermissions', 'Матрица на правата', '', true]]);
    vm.runInNewContext(source, {
        document: { querySelector: () => editor },
        window: { location: { replace(value) { destination = value; } } }
    });
    return {
        events, note, count, noMatches, groups, modal, focus,
        destination: () => destination,
        checked: () => [...inputs.values()].filter(row => row.input.checked).map(row => row.input.value),
        visible: () => [...inputs.values()].filter(row => !row.label.hidden).map(row => row.input.value),
        filter(value) { search.value = value; events.input(); },
        toggle(value) {
            const { input } = inputs.get(value);
            if (!input.disabled) input.checked = !input.checked;
            events.change({ target: input });
        }
    };
}

test('new role starts with no permissions and focuses its required name', () => {
    const page = openEditor();
    assert.equal(page.modal, true);
    assert.equal(page.focus, 'name');
    assert.deepEqual(page.checked(), []);
    page.toggle('Access.ManagePermissions');
    assert.deepEqual(page.checked(), []);
    assert.equal(openEditor({ errors: true }).focus, 'errors');
});

test('filtering by section and action leaves hidden parent permissions enabled on submit', () => {
    const page = openEditor();
    page.filter('  ПЛАЩАНИЯ   отчет ');
    assert.equal(page.noMatches.hidden, false);
    page.filter('  ПЛАЩАНИЯ   отчИ ');
    assert.deepEqual(page.visible(), ['Payments.Record']);
    assert.equal(page.noMatches.hidden, true);
    page.toggle('Payments.Record');
    assert.deepEqual(page.checked(), ['Orders.View', 'Payments.View', 'Payments.Record']);
    assert.equal(page.count.textContent, 3);
    assert.match(page.note.textContent, /Добавени/);
    page.filter('');
    assert.equal(page.visible().length, 7);
    page.toggle('Orders.View');
    assert.deepEqual(page.checked(), []);
    assert.equal(page.count.textContent, 0);
});

test('dependencies with multiple parents are counted once and cleared transitively', () => {
    const page = openEditor();
    page.toggle('Products.Create');
    assert.deepEqual(page.checked(), ['Products.View', 'Products.ChangePrice', 'Products.Create']);
    page.toggle('Products.ChangePrice');
    assert.deepEqual(page.checked(), ['Products.View']);
    page.toggle('Products.Create');
    page.toggle('Products.View');
    assert.deepEqual(page.checked(), []);
});

test('restoring catalog defaults also clears the filter and leaves protected grants off', () => {
    const page = openEditor({ builtIn: true });
    assert.equal(page.focus, 'search');
    page.toggle('Products.Create');
    page.toggle('Payments.Record');
    page.filter('Плащания');
    page.events.click();
    assert.deepEqual(page.checked(), ['Orders.View']);
    assert.equal(page.visible().length, 7);
    assert.equal(page.count.textContent, 1);
    const custom = openEditor();
    custom.toggle('Payments.Record');
    custom.events.click();
    assert.deepEqual(custom.checked(), []);
});

test('preview allows searching but never installs a grant handler or a reset action', () => {
    const page = openEditor({ preview: true });
    page.filter('Промяна на цени');
    assert.deepEqual(page.visible(), ['Products.ChangePrice']);
    assert.equal(page.events.change, undefined);
    assert.equal(page.events.click, undefined);
});

test('Escape follows the server-generated close link and older browsers retain an inline editor', () => {
    const page = openEditor();
    let prevented = false;
    page.events.cancel({ preventDefault() { prevented = true; } });
    assert.equal(prevented, true);
    assert.equal(page.destination(), '/admin/access');
    const inline = openEditor({ native: false });
    assert.equal(inline.modal, false);
    inline.toggle('Payments.View');
    assert.deepEqual(inline.checked(), ['Orders.View', 'Payments.View']);
});
