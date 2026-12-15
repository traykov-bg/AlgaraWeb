const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
const test = require('node:test');

const source = fs.readFileSync(path.join(__dirname, '../../Algara.Web/wwwroot/js/admin-shell.js'), 'utf8');

function shell(links, { compact = false, storageBlocked = false, desktop = true } = {}) {
    let selected, clicked;
    function element() {
        const events = {};
        return {
            children: [],
            get firstElementChild() { return this.children[0]; },
            get childElementCount() { return this.children.length; },
            setAttribute(key, value) { this[key] = value; },
            addEventListener(name, fn) { events[name] = fn; },
            event(name, props = {}) {
                const event = { preventDefault() { this.defaultPrevented = true; }, ...props };
                events[name](event);
                return event.defaultPrevented;
            },
            click() { clicked = this.href; },
            focus() { selected = this; },
            replaceChildren() { this.children = []; this.textContent = ''; },
            append(e) { this.children.push(e); }
        };
    }

    const sidebar = element(), breakpoint = element();
    breakpoint.matches = desktop;
    const nav = element(), input = element(), toggle = element(), opener = element(), results = element(), dialog = element();
    const document = element();
    document.createElement = element;
    document.getElementById = id => ({ 'admin-nav': nav, 'admin-sidebar': sidebar, 'admin-results': results })[id];
    document.querySelector = s => ({ '.admin-search': dialog, '.admin-find': opener, '.admin-toggle': toggle })[s]
        ?? (dialog.open ? dialog : null);
    document.body = { classList: {
        toggle(name, value) { compact = value; },
        contains() { return compact; }
    } };
    nav.querySelectorAll = selector => selector === 'details' ? [] : links.map(([textContent, route, query, group]) => ({
        textContent, href: 'https://example.test/shop/admin/' + route, dataset: { query },
        closest: () => group ? { querySelector: () => ({ textContent: group }) } : null
    }));
    // Razor may include a hidden field in the preceding dialog close form.
    const hidden = element();
    dialog.querySelector = selector => selector === 'input[type="search"]' ? input : hidden;
    dialog.showModal = () => { dialog.open = true; };
    opener.hidden = true;
    opener.querySelector = () => element();
    vm.runInNewContext(source, {
        document, URL, window: {
            matchMedia: () => breakpoint,
            bootstrap: { Offcanvas: { getInstance: el => el === sidebar ? { hide() { sidebar.dismissed = true; } } : null } }
        },
        sessionStorage: storageBlocked ? null : { getItem: () => String(compact), setItem() {} }
    });
    return {
        nav, toggle, opener, dialog, input, results, document, sidebar, breakpoint,
        search(value) { input.value = value; input.event('input'); return results.children; },
        press(key, target = input) { return dialog.event('keydown', { key, target }); },
        selected: () => selected, clicked: () => clicked
    };
}

test('search offers only links rendered for this staff member and matches Bulgarian group names', () => {
    const ui = shell([['Роли и права', 'access', null, 'Достъп'], ['История на достъпа', 'access/history', null, 'Достъп']]);
    ui.opener.event('click');
    assert.equal(ui.results.children.length, 2);
    assert.equal(ui.selected(), ui.input);
    assert.deepEqual(ui.search('ДОСТЪП   пра').map(link => link.textContent), ['Роли и права']);
    assert.equal(ui.search('Плащания').length, 0);
    assert.ok(ui.results.textContent.includes('Няма'));
    ui.press('Enter');
    assert.equal(ui.clicked(), undefined);
});

test('record lookup retains the application path, encodes the query and uses the selected report', () => {
    const ui = shell([['Поръчки', 'orders', 'search'], ['Запитвания', 'inquiries', 'q']]);
    ui.opener.event('click');
    const exact = ui.search('№ 525');
    assert.equal(exact[0].href, 'https://example.test/shop/admin/orders?search=525');
    assert.equal(exact[1].href, 'https://example.test/shop/admin/inquiries?q=525');
    const term = 'А & Б + 3#<Л>';
    const [order] = ui.search(term);
    assert.equal(new URL(order.href).searchParams.get('search'), term);
    assert.equal(order.textContent, 'Търси в „Поръчки“');
    assert.equal(ui.press('Enter'), true);
    assert.equal(ui.clicked(), order.href);
});

test('Ctrl+K works with Cyrillic keyboard and respects an open dialog or a claimed shortcut', () => {
    const ui = shell([['Поръчки', 'orders', 'search']]);
    const press = overrides => ui.document.event('keydown', { key: 'к', code: 'KeyK', ctrlKey: true, ...overrides });
    press({ defaultPrevented: true });
    press({ isComposing: true });
    assert.ok(!ui.dialog.open);
    assert.equal(press(), true);
    assert.equal(ui.selected(), ui.input);
    ui.search('Тест');
    press();
    assert.equal(ui.input.value, 'Тест');
    ui.press('ArrowDown');
    assert.equal(ui.selected(), ui.results.firstElementChild);
    ui.press('ArrowUp', ui.selected());
    assert.equal(ui.selected(), ui.input);
});

test('opening a group from the compact rail expands it without disrupting the mobile drawer', () => {
    for (const desktop of [true, false]) {
        const ui = shell([], { desktop, compact: true });
        const section = { open: false };
        const target = { closest: () => ({ parentElement: section }) };
        assert.equal(ui.toggle['aria-expanded'], 'false');
        ui.nav.event('click', { target });
        assert.equal(section.open, desktop);
        assert.equal(ui.toggle['aria-expanded'], String(desktop));
        assert.equal(ui.opener.hidden, true);
    }
});

test('blocked storage does not prevent navigation or search', () => {
    const ui = shell([['Потребители', 'users', 'search']], { storageBlocked: true });
    ui.toggle.event('click');
    assert.equal(ui.toggle['aria-expanded'], 'false');
    ui.opener.event('click');
    assert.equal(ui.results.firstElementChild.textContent, 'Потребители');
});

test('switching to desktop releases the drawer focus trap and mobile scroll lock', () => {
    const ui = shell([], { desktop: false });
    ui.breakpoint.event('change', { matches: false });
    assert.ok(!ui.sidebar.dismissed);
    ui.breakpoint.event('change', { matches: true });
    assert.ok(ui.sidebar.dismissed);
});
