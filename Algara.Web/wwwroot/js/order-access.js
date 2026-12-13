(function () {
    'use strict';
    const form = document.getElementById('order-access');
    if (!form) return;
    const token = form.querySelector('#order-access-token');
    const open = form.querySelector('[type="submit"]');
    if (!token || !open) return;

    token.value = window.location.hash.slice(1);
    history.replaceState(null, '', window.location.pathname);
    open.disabled = !token.value;
    if (!token.value) {
        const hint = form.querySelector('[data-missing-link]');
        if (hint) {
            hint.hidden = false;
        } else {
            const panel = document.querySelector('#receipt [data-open-link]');
            const missing = document.querySelector('#receipt [data-missing-link]');
            if (panel && missing) {
                panel.hidden = true;
                missing.hidden = false;
            }
        }
        return;
    }

    // Send only the language form. Keep the token local until the visitor
    // explicitly submits the order or inquiry access form.
    const error = form.querySelector('[data-language-error]');
    document.addEventListener('submit', async event => {
        const selector = event.target;
        if (!selector.matches('.algara-language-selector') || !event.submitter) return;
        event.preventDefault();
        if (open.disabled || event.submitter.value === document.documentElement.lang) return;
        open.disabled = true;
        try {
            const data = new FormData(selector);
            data.set('language', event.submitter.value);
            const response = await fetch(selector.action, { method: 'POST', mode: 'same-origin', body: data });
            if (!response.ok) throw new Error();
            history.replaceState(null, '', '#' + token.value);
            window.location.reload();
        } catch {
            open.disabled = false;
            if (error) error.hidden = false;
        }
    });
}());
