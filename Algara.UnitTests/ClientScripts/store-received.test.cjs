const { test } = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const vm = require('node:vm');
const source = fs.readFileSync(require.resolve('../../Algara.Web/wwwroot/js/store-received.js'), 'utf8');

function mount(print, images = []) {
    const button = { hidden: true, addEventListener(name, callback) { this[name] = callback; } };
    const receipt = {
        querySelector: key => key === '[data-receipt-print]' ? button : null,
        querySelectorAll: key => key === '.rxItem img' ? images : []
    };
    vm.runInNewContext(source, {
        document: { getElementById: id => id === 'receipt' ? receipt : null },
        window: { print }
    });
    return button;
}

test('the receipt is printed only on request and the button needs browser support', () => {
    assert.equal(mount().hidden, true);
    let prints = 0;
    const button = mount(() => prints++);
    assert.equal(button.hidden, false);
    assert.equal(prints, 0);
    button.click();
    assert.equal(prints, 1);
});

test('missing photos and swatches fall back both before and after script startup', () => {
    const image = (complete, naturalWidth) => ({
        complete, naturalWidth, removed: false,
        remove() { this.removed = true; },
        addEventListener(name, callback) { this[name] = callback; }
    });
    const good = image(true, 400);
    const broken = image(true, 0);
    const loading = image(false, 0);
    mount(null, [good, broken, loading]);
    assert.equal(good.removed, false);
    assert.equal(broken.removed, true);
    assert.equal(loading.removed, false);
    loading.error();
    assert.equal(loading.removed, true);
});
