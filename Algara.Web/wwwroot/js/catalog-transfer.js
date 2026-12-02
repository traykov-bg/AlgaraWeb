(() => {
    'use strict';
    const error = document.querySelector('.input-validation-error') || document.getElementById('import-errors');
    if (error) error.focus();
    const form = document.getElementById('catalog-confirm');
    if (form) form.addEventListener('submit', () => {
        if (form.checkValidity()) {
            const button = form.querySelector('button[type="submit"]');
            button.disabled = true;
            button.setAttribute('aria-busy', 'true');
        }
    });
})();
