(function initProduct(event) {
    'use strict';
    if (!event) document.addEventListener?.('admin:editor', initProduct);
    var kind = document.querySelector('[data-product-kind]');
    if (!kind) return;
    var form = kind.form;
    var goods = form.querySelectorAll('[data-product-goods]');
    var price = form.querySelector('[data-product-price]');

    function render() {
        goods.forEach(function (section) {
            section.hidden = kind.checked;
            // Fieldsets disable even dynamically created variant/parcel inputs,
            // while retaining every unsaved value when switching back to goods.
            if (section.tagName === 'FIELDSET') section.disabled = kind.checked;
            section.classList.toggle('d-none', kind.checked);
        });
        if (price) price.min = kind.checked ? '0' : '0.01';
    }

    kind.addEventListener('change', render);
    render();
    var firstError = form.querySelector('.input-validation-error:not([type="hidden"]):not(:disabled)');
    if (firstError && firstError.getClientRects().length) firstError.focus();
})();
