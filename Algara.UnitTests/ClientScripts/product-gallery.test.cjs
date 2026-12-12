const assert = require('node:assert/strict');
const test = require('node:test');
const { initializeGallery } = require('../../Algara.Web/wwwroot/js/product-gallery.js');

function node(dataset = {}, children = {}) {
    const attrs = {}, events = {}, classes = new Set();
    return {
        dataset, children, attrs, classes, style: {}, hidden: false,
        getAttribute: name => attrs[name],
        setAttribute: (name, value) => { attrs[name] = value; },
        removeAttribute: name => { delete attrs[name]; },
        get src() { return attrs.src; }, set src(value) { attrs.src = value; },
        classList: { toggle: (name, active) => active ? classes.add(name) : classes.delete(name) },
        querySelector: name => children[name],
        querySelectorAll: name => children[name] || [],
        addEventListener(name, handler) { events[name] = handler; },
        fire(name, args = {}) { events[name]({ target: this, preventDefault() {}, ...args }); },
        click() { this.fire('click'); },
        focus() { this.focused = true; },
        append(svg) { children.svg = svg; svg.remove = () => { delete children.svg; }; }
    };
}

function fixture(urls = ['/base.jpg', '/exact.jpg', '/side.jpg'], extras = true) {
    const items = urls.map(url => node({ galleryKind: 'photo', gallerySrc: url }, { img: node() }));
    if (!items.length) items.push(node({ galleryKind: 'blank' }));
    items[0].setAttribute('aria-pressed', 'true');
    const swatch = node({ galleryKind: 'swatch' }, { img: node() });
    swatch.hidden = true;
    const dimensions = node({ galleryKind: 'dimensions' }, { svg: { cloneNode: () => ({}) } });
    if (extras) items.push(swatch, dimensions);
    items.forEach(item => item.setAttribute('aria-label', item.dataset.galleryKind));

    const media = () => node({}, { img: node(), '.album-blank': node() });
    const main = media(), zoom = media(), dialogSteps = [node({ galleryStep: '-1' }), node({ galleryStep: '1' })];
    const dialog = node({}, { h2: node(), '.album-media': zoom, '.album-nav span': node(), '[data-gallery-step]': dialogSteps });
    dialog.showModal = () => { dialog.open = true; };
    dialog.close = () => { dialog.open = false; };
    const thumbs = node();
    thumbs.contains = target => items.includes(target);
    const previous = node({ galleryStep: '-1' }), next = node({ galleryStep: '1' });
    const detail = node(), note = node(), count = node(), open = node(), close = node();
    const gallery = node({
        productName: 'Chair', basePhotoNote: 'Base photo', exactPhotoNote: 'Exact photo', noPhotoNote: 'No photo'
    }, {
        '.album-open .album-media': main, '.album-thumbs': thumbs, '.album-count': count,
        '.album-controls': node(), '.album-caption': node(), '.album-discount': node(), '.album-lens': node(),
        '[data-variant-photo-note]': note, '[data-gallery-kind]': items, '[data-gallery-open]': open,
        '[data-gallery-dialog]': dialog, '[data-gallery-close]': close,
        '[data-gallery-step]': [previous, next, ...dialogSteps]
    });
    gallery.closest = () => detail;
    initializeGallery(gallery);
    const select = data => detail.fire('product:variant', { detail: { dataset: {
        image: '/exact.jpg', name: 'Linen / Beige', exactImage: 'true', ...data
    } } });
    return { gallery, detail, note, count, open, close, thumbs, previous, next, dialog, dialogSteps, main,
        items, photo: main.children.img, zoom, swatch, dimensions, select };
}

test('the gallery fits a square photo on wide displays without cropping the furniture', () => {
    const { main, photo } = fixture();
    Object.assign(main, { clientWidth: 720, clientHeight: 470 });
    for (const [width, height, fill] of [[1000, 1000, false], [800, 1200, false], [1296, 800, true], [2400, 900, false]]) {
        Object.assign(photo, { naturalWidth: width, naturalHeight: height });
        photo.fire('load');
        assert.equal(main.classes.has('fill-frame'), fill);
    }
});

test('selecting a thumbnail switches the main image and the single accessible selection', () => {
    const ui = fixture(undefined, false);
    ui.items[2].click();
    assert.equal(ui.photo.src, '/side.jpg');
    assert.deepEqual(ui.items.map(item => item.attrs['aria-pressed']), ['false', 'false', 'true']);
    assert.deepEqual(ui.items.map(item => item.classes.has('is-selected')), [false, false, true]);
    ui.items[0].click();
    assert.equal(ui.photo.src, '/base.jpg');
    assert.deepEqual(ui.items.map(item => item.attrs['aria-pressed']), ['true', 'false', 'false']);
});

test('independent galleries preserve each other and missing or single photo products are safe', () => {
    const first = fixture(['/first.jpg'], false), second = fixture(['/second.jpg', '/last.jpg']);
    const empty = fixture([], false);
    second.items[1].click();
    assert.equal(second.photo.src, '/last.jpg');
    assert.equal(first.photo.src, '/first.jpg');
    assert.equal(first.thumbs.hidden, true);
    assert.equal(first.open.disabled, false);
    assert.equal(empty.open.disabled, true);
    assert.equal(empty.main.children['.album-blank'].hidden, false);
});

test('a variant without its own image resets a previous exact photo to the base photo', () => {
    const ui = fixture();
    ui.select();
    assert.equal(ui.photo.src, '/exact.jpg');
    assert.equal(ui.note.textContent, 'Exact photo');
    ui.select({ image: '/base.jpg', exactImage: 'false' });
    assert.equal(ui.photo.src, '/base.jpg');
    assert.equal(ui.note.textContent, 'Base photo');
    assert.equal(ui.swatch.hidden, true);
});

test('viewing a general gallery image does not imply it shows the selected variant', () => {
    const ui = fixture();
    ui.select();
    ui.items[2].click();
    assert.equal(ui.note.textContent, 'Base photo');
    ui.items[1].click();
    assert.equal(ui.note.textContent, 'Exact photo');
});

test('arrows, keyboard shortcuts and horizontal swipe wrap and skip missing samples', () => {
    const ui = fixture(undefined, false);
    ui.previous.click();
    assert.equal(ui.count.textContent, '03 / 03');
    ui.next.click();
    assert.equal(ui.photo.src, '/base.jpg');
    ui.gallery.fire('keydown', { key: 'End', target: ui.items[0] });
    assert.equal(ui.items[2].focused, true);
    ui.gallery.fire('keydown', { key: 'Home', target: ui.items[2] });
    assert.equal(ui.photo.src, '/base.jpg');
    ui.main.fire('touchstart', { touches: [{ clientX: 100, clientY: 100 }] });
    ui.main.fire('touchend', { changedTouches: [{ clientX: 40, clientY: 110 }] });
    assert.equal(ui.photo.src, '/exact.jpg');
    ui.main.fire('touchstart', { touches: [{ clientX: 100, clientY: 100 }] });
    ui.main.fire('touchend', { changedTouches: [{ clientX: 40, clientY: 200 }] });
    assert.equal(ui.photo.src, '/exact.jpg');
});

test('native lightbox navigation preserves the selected product photo and closes', () => {
    const ui = fixture();
    ui.select();
    ui.open.click();
    assert.equal(ui.dialog.open, true);
    assert.equal(ui.zoom.children.img.src, '/exact.jpg');
    ui.dialogSteps[1].click();
    assert.equal(ui.zoom.children.img.src, '/side.jpg');
    assert.match(ui.dialog.children['.album-nav span'].textContent, /Base photo/);
    ui.close.click();
    assert.equal(ui.dialog.open, false);
    assert.equal(ui.photo.src, '/exact.jpg');
});

test('enlarged swatch follows the current option and clears a previous image for a plain color', () => {
    const ui = fixture();
    ui.select({ swatchImage: '/beige.jpg' });
    ui.detail.fire('product:swatch');
    assert.equal(ui.zoom.children.img.src, '/beige.jpg');
    ui.close.click();
    ui.select({ swatchHex: '#112233', name: 'Blue' });
    ui.detail.fire('product:swatch');
    assert.equal(ui.zoom.children.img.src, undefined);
    assert.equal(ui.zoom.style.backgroundColor, '#112233');
    assert.equal(ui.dialog.children.h2.textContent, 'Blue');
    ui.close.click();
    ui.select();
    assert.equal(ui.swatch.hidden, true);
    ui.detail.fire('product:swatch');
    assert.equal(ui.dialog.open, false);
});

test('diagram can be opened directly or viewed via its thumbnail, and never replaces subsequent photos', () => {
    const ui = fixture();
    ui.detail.fire('product:dimensions');
    assert.equal(ui.dialog.open, true);
    assert.ok(ui.zoom.children.svg);
    ui.close.click();
    ui.dimensions.click();
    assert.equal(ui.photo.hidden, true);
    assert.ok(ui.main.children.svg);
    assert.equal(ui.gallery.children['.album-discount'].hidden, true);
    ui.next.click();
    assert.equal(ui.main.children.svg, undefined);
    assert.equal(ui.photo.src, '/base.jpg');
    assert.equal(ui.gallery.children['.album-discount'].hidden, false);
});

test('a failed URL never stays labelled as an exact photo and other slides remain usable', () => {
    const ui = fixture();
    ui.select();
    ui.photo.tagName = 'IMG';
    ui.gallery.fire('error', { target: ui.photo });
    assert.equal(ui.note.textContent, 'No photo');
    assert.equal(ui.photo.hidden, true);
    assert.equal(ui.open.disabled, true);
    ui.previous.click();
    assert.equal(ui.photo.src, '/base.jpg');
    assert.equal(ui.photo.hidden, false);
    assert.equal(ui.open.disabled, false);
});
