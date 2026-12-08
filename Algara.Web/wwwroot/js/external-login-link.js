// The required password input and server validation also protect the form without JavaScript.
(function () {
    'use strict';
    const form = document.querySelector('[data-external-link-form]');
    if (!form) return;

    const password = form.querySelector('input[name="CurrentPassword"]');
    const providers = form.querySelectorAll('[data-provider-submit]');

    function updateProviders() {
        const empty = password.value.length === 0;
        providers.forEach(button => { button.disabled = empty; });
    }

    password.addEventListener('input', updateProviders);
    password.addEventListener('change', updateProviders);
    form.addEventListener('focusin', updateProviders);
    form.addEventListener('pointerover', updateProviders);
    window.addEventListener('focus', updateProviders);
    window.addEventListener('pageshow', updateProviders);
    updateProviders();

    const panel = document.getElementById('profile-link-panel');
    const toggle = document.getElementById('profile-link-toggle');
    const column = document.getElementById('profile-link-column');
    if (!panel || !toggle || !column) return;

    const hasLinkedProviders = column.querySelector('[data-linked-provider]') !== null;
    toggle.setAttribute('role', 'button');

    function togglePanel() {
        const opening = panel.hidden;
        panel.hidden = !opening;
        column.hidden = !opening && !hasLinkedProviders;
        toggle.setAttribute('aria-expanded', String(opening));
        if (opening) password.focus();
        else toggle.focus();
    }

    toggle.addEventListener('click', event => {
        event.preventDefault();
        togglePanel();
    });
    toggle.addEventListener('keydown', event => {
        if (event.key !== ' ') return;
        event.preventDefault();
        if (!event.repeat) togglePanel();
    });

    if (!panel.hidden && document.getElementById('profile-link-error')) password.focus();
})();
