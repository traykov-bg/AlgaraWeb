(function bindTransfer(event) {
    'use strict';
    if (!event) document.addEventListener('admin:editor', bindTransfer);
    const root = document.querySelector('.ac-transfer-body');
    if (!root) return;
    const error = root.querySelector('.input-validation-error, #import-errors');
    if (error) error.focus();
    const form = root.querySelector('#catalog-confirm');
    if (form) form.addEventListener('submit', () => {
        if (form.checkValidity()) {
            const button = form.querySelector('button[type="submit"]');
            button.disabled = true;
            button.setAttribute('aria-busy', 'true');
        }
    });
})();
