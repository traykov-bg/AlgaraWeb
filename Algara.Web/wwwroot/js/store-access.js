(() => {
    'use strict';

    const picture = document.querySelector('[data-access-fallback]');
    if (picture) {
        const fallback = () => {
            picture.parentElement.querySelector('.auTag')?.remove();
            picture.src = picture.dataset.accessFallback;
        };
        if (picture.complete && !picture.naturalWidth) fallback();
        else picture.addEventListener('error', fallback, { once: true });
    }

    const validator = window.jQuery?.validator;
    if (document.querySelector('#entry [data-val-mustbetrue]') && validator?.unobtrusive) {
        validator.addMethod('mustbetrue', (_, input) => input.checked);
        validator.unobtrusive.adapters.addBool('mustbetrue');
    }

    function reveal(button, visible) {
        const input = document.getElementById(button.getAttribute('aria-controls'));
        input.type = visible ? 'text' : 'password';
        button.setAttribute('aria-pressed', String(visible));
        button.setAttribute('aria-label', visible ? button.dataset.hide : button.dataset.show);
    }

    // The enquiry form can replace the navigation and dialog when switching languages.
    document.addEventListener('click', event => {
        const button = event.target.closest('.auReveal');
        if (button) reveal(button, button.getAttribute('aria-pressed') !== 'true');
    });

    function offset(form) {
        form.elements.TimeZoneOffset.value = -new Date().getTimezoneOffset();
    }

    document.querySelectorAll('[data-access-login]').forEach(offset);

    function showErrors(form, errors = {}) {
        const messages = { ...errors };
        let firstError;
        for (const field of form.querySelectorAll('[data-field-error]')) {
            const name = field.dataset.fieldError;
            const input = form.elements[name];
            field.textContent = messages[name]?.join(' ') || '';
            if (field.textContent) {
                input.setAttribute('aria-invalid', 'true');
                firstError ??= input;
            } else {
                input.removeAttribute('aria-invalid');
            }
            delete messages[name];
        }
        const alert = document.getElementById('loginModalAlert');
        alert.textContent = Object.values(messages).flat().join(' ');
        alert.hidden = !alert.textContent;
        firstError?.focus();
    }

    document.addEventListener('shown.bs.modal', event => {
        if (event.target.id !== 'loginModal') return;
        const form = document.getElementById('loginModalForm');
        offset(form);
        form.elements.Email.focus();
    });

    document.addEventListener('hidden.bs.modal', event => {
        if (event.target.id !== 'loginModal') return;
        const form = document.getElementById('loginModalForm');
        form.reset();
        reveal(form.querySelector('.auReveal'), false);
        showErrors(form);
    });

    document.addEventListener('submit', async event => {
        const form = event.target;
        if (!form.matches('[data-access-login]')) return;
        offset(form);
        if (form.id !== 'loginModalForm') return;

        event.preventDefault();
        const submit = document.getElementById('loginModalSubmit');
        if (submit.disabled) return;
        submit.disabled = true;
        showErrors(form);
        try {
            const response = await fetch(form.action, {
                method: 'POST',
                credentials: 'same-origin',
                headers: { 'X-Requested-With': 'XMLHttpRequest' },
                body: new FormData(form)
            });
            if (!response.ok) throw new Error();
            const result = await response.json();
            if (result.success) {
                const url = new URL(result.redirectUrl || '/', location.origin);
                location.assign(url.origin === location.origin ? url.href : '/');
                return;
            }
            if (!result.errors || !Object.keys(result.errors).length) throw new Error();
            showErrors(form, result.errors);
        } catch {
            showErrors(form, { '': [form.dataset.error] });
        } finally {
            submit.disabled = false;
        }
    });
})();
