(function () {
    'use strict';
    var form = document.querySelector('[data-account-email-token]');
    if (!form) return;
    var input = form.querySelector('input[name="Token"]');
    var pattern = /^[0-9a-f]{32}\.[A-Za-z0-9_-]{42}[AEIMQUYcgkosw048]$/;
    // A URL fragment is never part of the HTTP request. Clear it before any form submission.
    var fragment = window.location.hash.slice(1);
    if (window.location.hash) {
        window.history.replaceState(null, '', window.location.pathname + window.location.search);
        input.value = pattern.test(fragment) ? fragment : '';
    }
    const buttons = form.querySelectorAll('button[type="submit"]');
    const valid = pattern.test(input.value);
    const content = document.querySelector('[data-token-content]');
    if (content) content.hidden = !valid;
    buttons.forEach(button => { button.disabled = !valid; });
    if (!valid) {
        input.value = '';
        var message = document.querySelector('[data-token-missing]');
        if (message) {
            message.hidden = false;
            if (message.dataset?.title) {
                const heading = document.getElementById('auHeading');
                if (heading) heading.textContent = message.dataset.title;
                document.title = message.dataset.title + ' - Алгара';
            }
        }
        return;
    }

    // Only the original email link can restore its fragment on a language change.
    // Never reload a failed POST or put its retained form value in the URL.
    if (!fragment || form.dataset?.accountEmailToken !== 'entry') return;
    const languageError = document.querySelector('[data-language-error]');
    let switching = false;
    document.addEventListener('submit', async event => {
        const selector = event.target;
        if (!selector.matches('.algara-language-selector') || !event.submitter) return;
        event.preventDefault();
        if (switching || event.submitter.value === document.documentElement.lang) return;
        switching = true;
        buttons.forEach(button => { button.disabled = true; });
        try {
            const data = new FormData(selector);
            data.set('language', event.submitter.value);
            const response = await fetch(selector.action, { method: 'POST', mode: 'same-origin', body: data });
            if (!response.ok) throw new Error();
            window.history.replaceState(null, '', '#' + fragment);
            window.location.reload();
        } catch {
            switching = false;
            buttons.forEach(button => { button.disabled = false; });
            if (languageError) languageError.hidden = false;
        }
    });
})();
