const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
const test = require('node:test');

const source = fs.readFileSync(path.join(__dirname, '../../Algara.Web/wwwroot/js/store-home.js'), 'utf8');

function controls() {
    const buttons = [{}, {}].map(() => ({ addEventListener(type, fn) { this[type] = fn; } }));
    return { hidden: true, querySelectorAll: () => buttons, back: buttons[0], next: buttons[1] };
}

function fixture(length, columns = 4) {
    let active = -1;
    const grid = {
        columns,
        children: Array.from({ length }, (_, i) => ({
            hidden: false,
            offsetLeft: 35 + 120 * i,
            classList: { toggle(name, on) { this[name] = on; } },
            focus() { active = i; }
        }))
    };
    const context = {
        module: {},
        window: { addEventListener(type, fn) { this[type] = fn; } },
        getComputedStyle: element => ({ getPropertyValue: name => name === '--columns' ? String(element.columns) : '' }),
        matchMedia: query => ({ matches: context.reduced && query === '(prefers-reduced-motion: reduce)' })
    };
    vm.runInNewContext(source, context);
    return { ...context.module.exports, grid, context, active: () => active };
}

function hero({ length = 3, reduced = false } = {}) {
    const { grid, context, initializeHero } = fixture(length);
    const events = {
        addEventListener(type, fn) { this[type] = fn; },
        setAttribute(name, value) { this[name] = value; }
    };
    const motion = { ...events, matches: reduced };
    const page = { ...events, hidden: false, activeElement: null };
    const link = { ...events };
    const slides = {
        ...grid, ...events, ownerDocument: page,
        contains: element => element === link,
        querySelectorAll: selector => selector === 'a' ? [link] : []
    };
    const images = slides.children.map((slide, i) => {
        slide.inert = i !== 0;
        const image = { loading: i === 0 ? 'eager' : 'lazy' };
        slide.querySelector = selector => selector === 'img' ? image : null;
        return image;
    });
    const toggle = {
        ...events, dataset: { pause: 'Пауза', play: 'Пусни' },
        classList: { toggle(name, on) { this[name] = on; } }
    };
    const fields = { progress: { value: 1 }, b: { textContent: '01' } };
    const bar = {
        ...controls(),
        querySelectorAll() { return [this.back, this.next, toggle]; },
        querySelector: selector => fields[selector]
    };
    let now = 0;
    let timer;
    context.matchMedia = query => {
        assert.equal(query, '(prefers-reduced-motion: reduce)');
        return motion;
    };
    context.setTimeout = (fn, delay) => {
        assert.equal(timer, undefined, 'only one timer may be pending');
        assert.equal(delay, 5000);
        timer = { fn, due: now + delay };
        return timer;
    };
    context.clearTimeout = id => { if (id === timer) timer = undefined; };
    function advance(ms) {
        const end = now + ms;
        while (timer && timer.due <= end) {
            const { due, fn } = timer;
            now = due;
            timer = undefined;
            fn();
        }
        now = end;
    }
    function check(current, running) {
        assert.deepEqual(slides.children.map(slide => slide.inert), slides.children.map((_, i) => i !== current - 1));
        assert.equal(fields.progress.value, current);
        assert.equal(fields.b.textContent, String(current).padStart(2, '0'));
        assert.equal(Boolean(timer), running);
    }
    initializeHero(slides, bar);
    return { bar, slides, toggle, images, page, link, motion, advance, check };
}

test('hero advances every five seconds, prepares the next image and wraps with just one active slide', () => {
    const { bar, images, advance, check } = hero();
    assert.equal(bar.hidden, false);
    assert.deepEqual(images.map(image => image.loading), ['eager', 'eager', 'lazy']);
    advance(4999);
    check(1, true);
    advance(1);
    check(2, true);
    assert.equal(images[2].loading, 'eager');
    advance(5000);
    check(3, true);
    advance(5000);
    check(1, true);
});

test('manual hero navigation wraps and starts a fresh full interval without a second timer', () => {
    const { bar, advance, check } = hero();
    advance(4900);
    bar.back.click();
    check(3, true);
    advance(4999);
    check(3, true);
    bar.next.click();
    check(1, true);
    advance(4999);
    check(1, true);
    advance(1);
    check(2, true);
});

test('pause is announced, persists through manual navigation and ends only on play', () => {
    const { bar, toggle, slides, page, advance, check } = hero();
    assert.equal(toggle['aria-label'], 'Пауза');
    assert.equal(slides['aria-live'], 'off');
    toggle.click();
    assert.equal(toggle['aria-label'], 'Пусни');
    assert.equal(toggle.classList.paused, true);
    assert.equal(slides['aria-live'], 'polite');
    bar.next.click();
    page.visibilitychange();
    advance(10000);
    check(2, false);
    toggle.click();
    assert.equal(toggle.classList.paused, false);
    assert.equal(toggle['aria-label'], 'Пауза');
    assert.equal(slides['aria-live'], 'off');
    advance(5000);
    check(3, true);
});

test('reduced motion prevents autoplay on load and stops active playback when enabled later', () => {
    const { toggle, check, advance, motion } = hero({ reduced: true });
    check(1, false);
    assert.equal(toggle['aria-label'], 'Пусни');
    motion.change({ matches: false });
    check(1, false);
    toggle.click();
    advance(5000);
    check(2, true);
    motion.change({ matches: true });
    check(2, false);
});

test('autoplay waits until the page is visible and the link loses both hover and focus', () => {
    const { page, link, slides, check, advance } = hero();
    page.hidden = true;
    page.visibilitychange();
    advance(5000);
    check(1, false);
    page.hidden = false;
    page.visibilitychange();
    check(1, true);
    page.activeElement = link;
    slides.focusin();
    check(1, false);
    link.pointerenter({ pointerType: 'mouse' });
    link.pointerleave();
    check(1, false);
    page.activeElement = null;
    slides.focusout();
    check(1, true);
    link.pointerenter({ pointerType: 'mouse' });
    check(1, false);
    link.pointerleave();
    check(1, true);
    link.pointerenter({ pointerType: 'touch' });
    advance(5000);
    check(2, true);
});

test('single slide and small category lists need no controls', () => {
    const { bar, check } = hero({ length: 1 });
    assert.equal(bar.hidden, true);
    check(1, false);
    const { grid, initializeCategories } = fixture(1);
    initializeCategories(grid, null, null);
    assert.equal(grid.children[0].hidden, false);
});

function offers(length, columns) {
    const { grid, context, active, initializeOffers } = fixture(length, columns);
    const bar = controls();
    const rail = {
        ...grid,
        scrollLeft: 0,
        classList: { add() {}, toggle(name, on) { this[name] = on; } },
        style: { setProperty(name, value) { this[name] = value; } },
        get clientWidth() { return this.columns * 120 - 10; },
        get scrollWidth() { return (length + Number(this.style['--empty'])) * 120 - 10; },
        addEventListener(type, fn) { this[type] = fn; },
        scrollTo({ left, behavior }) {
            this.scrollLeft = left;
            this.behavior = behavior;
            this.scroll();
        }
    };
    initializeOffers(rail, bar);
    return {
        bar, rail, context, active,
        starts: () => rail.children.map((card, i) => card.classList['page-start'] ? i : null).filter(i => i !== null),
        key(key, modifiers) {
            let prevented = false;
            rail.keydown({ key, target: rail.children[active()] || rail, preventDefault() { prevented = true; }, ...modifiers });
            return prevented;
        }
    };
}

test('desktop advances by four and leaves space after the last two products', () => {
    const { bar, rail, starts } = offers(10, 4);
    assert.deepEqual(starts(), [0, 4, 8]);
    assert.equal(rail.classList.partial, true);
    assert.equal(rail.style['--empty'], 2);
    assert.equal(bar.back.disabled, true);
    bar.next.click();
    assert.equal(rail.scrollLeft, 480);
    assert.equal(rail.behavior, 'smooth');
    assert.equal(bar.back.disabled, false);
    assert.equal(bar.next.disabled, false);
    bar.next.click();
    assert.equal(rail.scrollLeft, 960);
    assert.equal(bar.next.disabled, true);
    bar.back.click();
    assert.equal(rail.scrollLeft, 480);
});

test('a single desktop page becomes two mobile pages after resize', () => {
    const { bar, rail, starts, context } = offers(4, 4);
    assert.equal(bar.hidden, true);
    rail.columns = 2;
    context.window.resize();
    assert.equal(bar.hidden, false);
    assert.deepEqual(starts(), [0, 2]);
    assert.equal(rail.classList.partial, false);
    context.reduced = true;
    bar.next.click();
    assert.equal(rail.scrollLeft, 240);
    assert.equal(rail.behavior, 'instant');
    assert.equal(bar.next.disabled, true);
    bar.back.click();
    assert.equal(rail.scrollLeft, 0);
});

test('keyboard paging preserves column, clamps on a partial page and respects browser shortcuts', () => {
    const { rail, key, active } = offers(5, 2);
    assert.equal(rail.style['--empty'], 1);
    rail.children[1].focus();
    assert.equal(key('ArrowRight'), true);
    assert.equal(active(), 3);
    assert.equal(rail.scrollLeft, 240);
    key('ArrowRight');
    assert.equal(active(), 4);
    assert.equal(rail.scrollLeft, 480);
    assert.equal(key('ArrowLeft', { altKey: true }), false);
    assert.equal(key('Tab'), false);
    assert.equal(active(), 4);
    key('ArrowLeft');
    assert.equal(active(), 2);
    key('Home');
    assert.equal(active(), 0);
    key('End');
    assert.equal(active(), 4);
});

test('categories start at four, add two rows at the current width and stop at the last card', () => {
    const { grid, initializeCategories, active } = fixture(18);
    const more = { hidden: true, addEventListener(type, fn) { this[type] = fn; } };
    const count = { dataset: { format: '{0} от {1}' } };
    function check(shown) {
        assert.deepEqual(grid.children.map(card => card.hidden), grid.children.map((_, i) => i >= shown));
        assert.equal(count.textContent, shown + ' от 18');
        assert.equal(more.hidden, shown === 18);
    }
    initializeCategories(grid, more, count);
    check(4);
    more.click({ detail: 1 });
    check(12);
    assert.equal(active(), -1);
    grid.columns = 2;
    more.click({ detail: 0 });
    check(16);
    assert.equal(active(), 12);
    more.click({ detail: 1 });
    check(18);
    assert.equal(active(), 16);
});

test('switching languages restores the visible categories and bounds the count', () => {
    for (const [requested, expected] of [[12, 12], [50, 15], [-3, 4], [4.5, 4], [NaN, 4]]) {
        const { grid, initializeCategories } = fixture(15);
        const more = { addEventListener(type, fn) { this[type] = fn; } };
        const count = { dataset: { format: '{0} of {1}' } };
        const shown = initializeCategories(grid, more, count, requested);
        assert.equal(shown(), expected);
        assert.equal(grid.children.filter(card => !card.hidden).length, expected);
        assert.equal(count.textContent, expected + ' of 15');
        assert.equal(more.hidden, expected === 15);
    }
});
