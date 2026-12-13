(function () {
    'use strict';
    const root = document.querySelector('.prAccount');
    if (!root) return;

    const password = root.querySelector('.prPassword');
    if (password) {
        const next = password.elements['Password.NewPassword'];
        const repeat = password.elements['Password.ConfirmPassword'];
        function validate() {
            repeat.setCustomValidity(repeat.value && next.value !== repeat.value ? repeat.dataset.mismatch : '');
        }
        next.addEventListener('input', validate);
        repeat.addEventListener('input', validate);
    }

    const deletion = root.querySelector('#prDelete');
    if (deletion) {
        const confirm = deletion.querySelector('[name="DeleteAccount.ConfirmDeletion"][type="checkbox"]');
        const submit = deletion.querySelector('[type="submit"]');
        const update = () => { submit.disabled = !confirm.checked; };
        confirm.addEventListener('change', update);
        window.addEventListener('pageshow', update);
        deletion.addEventListener('close', () => {
            deletion.querySelector('[type="password"]').value = '';
            confirm.checked = false;
            update();
        });
        update();
    }

    function prepareAddress(dialog, address) {
        const heading = dialog.querySelector('#addressModalTitle');
        heading.textContent = address.N ? heading.dataset.edit : heading.dataset.new;
        // A fresh selection uses the versions of the displayed address book.
        // On a failed POST we instead open the server-rendered fields unchanged.
        dialog.querySelectorAll('input[name^="Address."]').forEach(input => {
            const field = input.name.slice('Address.'.length);
            if (field !== 'IsDefault') {
                input.value = address[field] ?? '';
            } else if (input.type === 'checkbox') {
                input.checked = input.disabled = address.IsDefault;
            } else {
                input.disabled = !address.IsDefault;
            }
            input.classList.remove('input-validation-error');
            input.removeAttribute('aria-invalid');
        });
        dialog.querySelectorAll('.field-validation-error, .validation-summary-errors').forEach(error => {
            error.textContent = '';
        });
    }

    function plainClick(event) {
        return !event.defaultPrevented && !event.ctrlKey && !event.shiftKey && !event.altKey && !event.metaKey && event.button === 0;
    }

    root.querySelectorAll('.prDialog').forEach(dialog => {
        if (!dialog.showModal) return;
        const cancel = dialog.querySelector('[data-pr-close]');
        cancel.addEventListener('click', event => {
            if (!plainClick(event)) return;
            event.preventDefault();
            dialog.close();
        });
        if (dialog.open) {
            dialog.removeAttribute('open');
            dialog.showModal();
            dialog.querySelector('.input-validation-error:not([type="hidden"])')?.focus();
        }
    });

    root.querySelectorAll('[data-pr-open]').forEach(link => {
        const dialog = document.getElementById(link.getAttribute('aria-controls'));
        if (!dialog?.showModal) return;
        link.addEventListener('click', event => {
            if (!plainClick(event)) return;
            if (link.dataset.address) prepareAddress(dialog, JSON.parse(link.dataset.address));
            event.preventDefault();
            dialog.showModal();
        });
    });
})();
