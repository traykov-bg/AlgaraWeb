(() => {
    'use strict';
    const page = document.querySelector('[data-service-registers]');
    const settings = window.algaraSettings;
    if (!page || !settings || !window.fetch || !window.DOMParser) return;

    const notice = page.querySelector('[data-register-notice]');
    const editor = 'service-registers';
    const labels = page.dataset;
    let timer;

    function dismiss() {
        clearTimeout(timer);
        notice.hidden = true;
    }
    function resume() {
        clearTimeout(timer);
        timer = setTimeout(dismiss, 5000);
    }
    notice.querySelector('[data-save-notice-close]').addEventListener('click', dismiss);
    notice.addEventListener('mouseenter', () => clearTimeout(timer));
    notice.addEventListener('mouseleave', resume);
    notice.addEventListener('focusin', () => clearTimeout(timer));
    notice.addEventListener('focusout', resume);

    function showErrors(form, errors) {
        const summary = document.createElement('div');
        summary.dataset.saveErrors = '';
        summary.className = 'text-danger mt-2';
        summary.setAttribute('role', 'alert');
        summary.textContent = [...new Set(Object.values(errors).flat())].join(' ') || labels.invalid;
        const submit = form.querySelector('[type="submit"]');
        (submit.closest('footer') || submit).before(summary);
        for (const field of form.elements) {
            if (field.type !== 'hidden' && Object.hasOwn(errors, field.name))
                field.setAttribute('aria-invalid', 'true');
        }
    }

    // Insert the new row in the server's sort order without replacing the open
    // editors or their original values, which protect against concurrent saves.
    function addStores(response) {
        const updated = response.querySelector('[data-store-list]');
        if (!updated) throw new Error();
        const table = page.querySelector('[data-store-list]');
        if (!table) {
            page.querySelector('[data-store-empty]').replaceWith(updated);
            return;
        }
        let next = null;
        for (const row of [...updated.querySelectorAll('[data-store-n]')].reverse()) {
            const existing = table.querySelector('[data-store-n="' + row.dataset.storeN + '"]');
            if (!existing) table.tBodies[0].insertBefore(row, next);
            next = existing || row;
        }
    }

    function replaceSaved(form, kind, response) {
        const selector = '[data-register-form="' + kind + '"]';
        let current = form;
        let fresh = response.querySelector(selector);
        if (kind === 'store' || kind === 'new-store' || kind === 'invoice') {
            const version = '[name="OwnCompany.Version"]';
            if (response.querySelector(version)?.value !== page.querySelector(version).value) throw new Error();
        }
        if (kind === 'store') {
            current = form.closest('[data-store-n]');
            fresh = response.querySelector('[data-store-n="' + current.dataset.storeN + '"]');
        } else if (kind === 'company' || kind === 'invoice') {
            const panel = kind === 'company' ? '#document-registers' : '#invoice-numbers';
            current = form.closest(panel);
            fresh = response.querySelector(panel);
        }
        if (!fresh) throw new Error();
        if (kind === 'new-store') addStores(response);
        const savedForm = fresh.matches(selector) ? fresh : fresh.querySelector(selector);
        if (kind === 'invoice' || kind === 'store') {
            const details = savedForm?.closest('details');
            if (details) details.open = true;
        }
        current.replaceWith(fresh);
        settings.init();
        document.dispatchEvent(new CustomEvent('admin:registers-updated', { detail: kind }));
        return savedForm;
    }

    page.addEventListener('submit', async event => {
        const form = event.target;
        const kind = form.dataset.registerForm;
        if (!kind || event.defaultPrevented) return;
        // Handle before the shared native-submit guard. In-flight changes are
        // still unsaved if the user actually tries to leave the page.
        event.preventDefault();
        if (page.hasAttribute('aria-busy')) return;
        dismiss();
        form.querySelector('[data-save-errors]')?.remove();
        for (const field of form.querySelectorAll('[aria-invalid="true"]')) field.removeAttribute('aria-invalid');

        const scope = kind === 'company' ? form.closest('#document-registers') : form;
        if (kind === 'company' && [...scope.querySelectorAll('form')].some(other => other !== form && settings.dirty(other))) {
            showErrors(form, { company: [labels.companyDrafts] });
            return;
        }

        const button = form.querySelector('[type="submit"]');
        const caption = button.textContent;
        const data = new FormData(form);
        const focused = form.contains(document.activeElement);
        let target = form;
        page.setAttribute('aria-busy', 'true');
        button.textContent = labels.pending;
        scope.inert = true;
        try {
            const response = await fetch(form.action, {
                method: 'POST', mode: 'same-origin', cache: 'no-store', redirect: 'error',
                headers: { 'X-Algara-Editor': editor }, body: data
            });
            if (response.status === 422) {
                showErrors(form, (await response.json()).errors);
                return;
            }
            if (!response.ok || response.redirected || response.headers.get('X-Algara-Editor') !== editor)
                throw new Error();
            const fragment = new DOMParser().parseFromString(await response.text(), 'text/html');
            target = replaceSaved(form, kind, fragment);
            notice.querySelector('span').textContent = kind === 'services' || kind === 'retail'
                ? labels.saved : labels.registerSaved;
            notice.hidden = false;
            resume();
        } catch {
            // A lost response can follow a committed write. Never replay it automatically.
            showErrors(form, { save: [labels.failure] });
        } finally {
            scope.inert = false;
            button.textContent = caption;
            page.removeAttribute('aria-busy');
            if (focused && document.activeElement === document.body)
                target?.querySelector('[type="submit"]:enabled')?.focus({ preventScroll: true });
        }
    }, true);
})();
