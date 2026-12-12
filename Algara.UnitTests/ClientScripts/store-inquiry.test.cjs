const test = require('node:test');
const assert = require('node:assert/strict');
const { validateFiles, submittedLength, reviewValues } = require('../../Algara.Web/wwwroot/js/store-inquiry.js');

const accept = '.jpg,.jpeg,.png,.webp,.pdf';
const maxBytes = 5 * 1024 * 1024;
const file = (name, size = 1) => ({ name, size });
const field = (label, value) => ({ value, labels: [{ textContent: label }] });

test('inquiry attachments are optional', () => {
    assert.equal(validateFiles([], 5, maxBytes, accept), null);
});

test('inquiry allows all five formats at the exact count and per-file size limits', () => {
    const files = ['Диван.JPG', 'detail.Jpeg', 'стена.png', 'Sample.WebP', 'sketch.v2.PDF']
        .map(name => file(name, maxBytes));
    assert.equal(validateFiles(files, 5, maxBytes, accept), null);
    assert.equal(validateFiles([...files, file('extra.jpg')], 5, maxBytes, accept), 'limit');
});

test('inquiry rejects one empty or oversized file even when the remaining files are valid', () => {
    for (const size of [0, maxBytes + 1]) {
        const files = [file('photo.jpg'), file('sketch.pdf', size), file('room.png')];
        assert.equal(validateFiles(files, 5, maxBytes, accept), 'file');
    }
});

test('inquiry checks the final extension, not a partial match or an earlier suffix', () => {
    for (const name of ['plan.pdf.txt', 'room.svg', 'image.jpgx', 'jpeg', 'photo.']) {
        assert.equal(validateFiles([file(name)], 5, maxBytes, accept), 'file', name);
    }
});

test('inquiry uses the count, size and accepted formats supplied by the form', () => {
    const files = [file('first.pdf', 12), file('second.pdf', 15)];
    assert.equal(validateFiles(files, 1, 15, '.pdf'), 'limit');
    assert.equal(validateFiles(files, 2, 14, '.pdf'), 'file');
    assert.equal(validateFiles(files, 2, 15, '.png'), 'file');
    assert.equal(validateFiles(files, 2, 15, '.pdf'), null);
});

test('inquiry description counts each submitted newline as CRLF, including consecutive and mixed endings', () => {
    for (const ending of ['\n', '\r', '\r\n']) {
        assert.equal(submittedLength('a' + ending + 'b'), 4);
    }
    assert.equal(submittedLength('\r\n\nA\rB\r\n'), 10);
    assert.equal(submittedLength(''), 0);
});

test('inquiry length matches server UTF-16 units at the description limit', () => {
    const description = 'а'.repeat(3996) + '\n🪑';
    assert.equal(submittedLength(description), 4000);
    assert.equal(submittedLength(description + ' '), 4001);
});

test('inquiry review preserves field order and internal whitespace while skipping blank optional fields', () => {
    const fields = [
        field(' Материали ', '   '),
        field(' Име * ', '  Ана Петрова '),
        field('Имейл', ''),
        field('Телефон*', ' 0888 12 34 56 '),
        field('Описание *', '\n  Ниша  120 см\nВисочина 200 см  ')
    ];
    assert.deepEqual(reviewValues(fields), [
        ['Име', 'Ана Петрова'],
        ['Телефон', '0888 12 34 56'],
        ['Описание', 'Ниша  120 см\nВисочина 200 см']
    ]);
});

test('inquiry review strips only the required marker and keeps user text literal', () => {
    assert.deepEqual(reviewValues([
        field('Size (W * H) *', ' 0 '),
        field('Notes', ' <model> & "fabric" * ')
    ]), [['Size (W * H)', '0'], ['Notes', '<model> & "fabric" *']]);
    assert.deepEqual(reviewValues([field('Notes', ' \t\n ')]), []);
});

// Exercise the same change, drop and remove handlers as the real multipart input.
function attachArea(initial = []) {
    const vm = require('node:vm');
    const fs = require('node:fs');
    const source = fs.readFileSync(require.resolve('../../Algara.Web/wwwroot/js/store-inquiry.js'), 'utf8');
    const events = {};
    const make = () => ({
        children: [], classList: { add() {}, remove() {} },
        append(...nodes) { this.children.push(...nodes); },
        replaceChildren() { this.children = []; },
        setAttribute(name, value) { this[name] = value; },
        addEventListener(type, handler) { this[type] = handler; },
        querySelectorAll() { return this.children.map(row => row.children.at(-1)); },
        focus() { this.focused = true; }
    });
    const picker = Object.assign(make(), { files: initial, accept });
    const drop = make(), error = make(), list = make();
    const nodes = { 'input[type=file]': picker, label: drop, '[role=alert]': error, '[data-file-list]': list };
    const area = {
        dataset: { fileLimit: '5', fileMax: String(maxBytes), limitMessage: 'count', fileMessage: 'invalid', remove: 'Remove file' },
        querySelector(selector) { return nodes[selector]; },
        addEventListener(type, handler) { events[type] = handler; }
    };
    class DataTransfer {
        files = [];
        items = { add: entry => this.files.push(entry) };
    }
    const context = { module: { exports: {} }, DataTransfer, document: { createElement: make } };
    vm.runInNewContext(source, context);
    context.module.exports.attachments(area);
    return {
        picker, list, error,
        select(...files) { picker.files = files; events.change({ target: picker }); },
        drop(...files) { drop.drop({ preventDefault() {}, dataTransfer: { files } }); },
        remove(index) { list.children[index].children.at(-1).click(); }
    };
}

test('repeated file choices and drops keep the submitted FileList identical to the displayed attachments', () => {
    const page = attachArea();
    const photo = file('<room>.png'), drawing = file('plan.pdf', 1048576);
    page.select(photo);
    page.drop(drawing);
    assert.deepEqual(page.picker.files, [photo, drawing]);
    assert.equal(page.list.children[0].children[0].textContent, '<room>.png');
    assert.equal(page.list.children[1].children[1].textContent, '1.0 MB');
    assert.equal(page.list.children[0].children[2]['aria-label'], 'Remove file <room>.png');
    page.remove(0);
    assert.deepEqual(page.picker.files, [drawing]);
    assert.equal(page.list.children.length, 1);
    page.remove(0);
    assert.deepEqual(page.picker.files, []);
    assert.equal(page.picker.focused, true);
});

test('a rejected batch restores the previous native selection and a valid retry clears the error', () => {
    const previous = file('same.jpg'), another = file('same.jpg');
    const page = attachArea([previous]);
    page.select(file('empty.png', 0));
    assert.equal(page.error.textContent, 'invalid');
    assert.deepEqual(page.picker.files, [previous]);
    page.drop(...Array.from({ length: 5 }, () => file('extra.jpg')));
    assert.equal(page.error.textContent, 'count');
    assert.equal(page.list.children.length, 1);
    page.select(another);
    assert.equal(page.error.textContent, '');
    assert.equal(page.picker.files.length, 2);
    assert.equal(page.picker.files[0], previous);
    assert.equal(page.picker.files[1], another);
});
