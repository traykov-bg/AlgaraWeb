(function () {
    'use strict';
    const root = document.querySelector('.prAccount');
    if (!root || !window.fetch || !window.FormData || !window.DOMParser) return;

    // Keep only the choices for the exact link versions in this page. A changed
    // membership must never inherit an unsaved grant after a refresh.
    const choices = new Map();
    const key = row => row.action + '/' + row.elements.UserN.value;
    const version = row => row.elements.ExpectedVersion.value;
    const locationPicker = () => root.querySelector('#siteN');
    let busy = false;

    function update(row) {
        const select = row.elements.ViewAll;
        const dirty = !select.selectedOptions[0].defaultSelected;
        const saved = row.querySelector('[data-saved]');
        row.querySelector('button').disabled = !dirty;
        row.querySelector('[data-unsaved]').hidden = !dirty;
        if (dirty || !saved.hidden)
            choices.set(key(row), { version: version(row), value: dirty ? select.value : 'saved' });
        else choices.delete(key(row));
    }

    function initialize() {
        const picker = locationPicker();
        if (picker) picker.form.querySelector('button').hidden = true;
        for (const row of root.querySelectorAll('.svRow')) {
            const previous = choices.get(key(row));
            if (previous?.version === version(row)) {
                if (previous.value === 'saved') row.querySelector('[data-saved]').hidden = false;
                else row.elements.ViewAll.value = previous.value;
            } else if (previous && previous.value !== 'saved') {
                root.querySelector('[data-site-conflict]').hidden = false;
            }
            update(row);
        }
    }

    function lock(value) {
        busy = value;
        root.setAttribute('aria-busy', String(value));
        for (const field of root.querySelectorAll('.svAccess select')) field.disabled = value;
        for (const row of root.querySelectorAll('.svRow')) {
            if (value) row.querySelector('button').disabled = true;
            else update(row);
        }
    }

    root.addEventListener('change', event => {
        const field = event.target;
        if (field === locationPicker()) field.form.requestSubmit();
        else if (field.name === 'ViewAll') {
            field.form.querySelector('[data-saved]').hidden = true;
            update(field.form);
        }
    });

    document.addEventListener('submit', async event => {
        const form = event.target;
        const language = form.matches('.algara-language-selector') && event.submitter?.value;
        const row = form.matches('.svRow');
        const site = form.matches('.svAccess .prSites');
        if (!row && !site && !language) return;
        event.preventDefault();
        if (busy || (row && form.querySelector('button').disabled)) return;

        const menu = document.getElementById('storeMenu');
        const closing = menu?.classList.contains('show') ? new Promise(resolve => {
            menu.addEventListener('hidden.bs.modal', resolve, { once: true });
            bootstrap.Modal.getInstance(menu).hide();
        }) : null;
        if (language === document.documentElement.lang) return;

        // Only the selected row posts its user, version and choice. Follow the
        // normal redirect so that permissions and versions come from a fresh GET.
        const data = new FormData(form);
        if (language) data.set('language', language);
        const url = new URL(form.action, location.href);
        const options = { mode: 'same-origin', cache: 'no-store' };
        if (site) url.searchParams.set('siteN', data.get('siteN'));
        else Object.assign(options, { method: 'POST', body: data });
        const expectedSite = site ? data.get('siteN') : root.querySelector('.svAccess').dataset.site;
        lock(true);
        try {
            const response = await fetch(url, options);
            if ([401, 403, 404].includes(response.status)) return location.reload();
            if (!response.ok) throw new Error();
            const page = new DOMParser().parseFromString(await response.text(), 'text/html');
            const access = page.querySelector('.svAccess');
            if (!access || root.querySelector('.prIdentity')?.textContent !== page.querySelector('.prIdentity')?.textContent)
                return location.reload();
            if (access.dataset.site !== expectedSite || (language && page.documentElement.lang !== language))
                throw new Error();
            await closing;
            if (row) choices.delete(key(form));
            if (language || page.documentElement.lang !== document.documentElement.lang) {
                algaraTranslateNavigation(page);
                // Keep the profile menu's click and Escape handlers.
                const menu = root.querySelector('.prMobile');
                const translated = page.querySelector('.prMobile');
                menu.replaceChildren(...translated.childNodes);
                translated.replaceWith(menu);
                root.querySelector('.prLayout').replaceWith(page.querySelector('.prLayout'));
            } else {
                root.querySelector('.svAccess').replaceWith(access);
            }
            if (site) {
                history.replaceState(history.state, '', url);
                for (const field of document.querySelectorAll('.algara-language-selector input[name="returnUrl"]')) {
                    field.value = url.pathname + url.search;
                }
            }
            initialize();
            const focus = access.querySelector('.prError:not([hidden])') ||
                (row ? document.getElementById(form.id)?.elements.ViewAll : site ? locationPicker() : null);
            (focus || root.querySelector('#prHeading')).focus({ preventScroll: true });
        } catch {
            // Do not retry a write when the outcome is unknown.
            if (site) locationPicker().value = root.querySelector('.svAccess').dataset.site;
            root.querySelector('[data-site-alert]').hidden = false;
        } finally {
            lock(false);
        }
    });

    initialize();
})();
