(() => {
    'use strict';
    // Keep the native field and its selected value, including any inactive
    // company already assigned to this partner. Typing alone never reassigns it.
    function searchableChoices(scope) {
        const selectors = '.client-edit select[name="GroupN"], .client-edit select[name="ParentN"], .client-edit [data-company-choice]';
        for (const select of scope.querySelectorAll(selectors)) {
            if (select.disabled || select.options.length < 8) continue;
            const search = document.createElement('input');
            search.className = 'form-control mb-2';
            search.type = 'search';
            search.autocomplete = 'off';
            search.placeholder = select.id === 'CompanyPartnerN' ? 'Търси фирма по име или ЕИК' : 'Търси група по име или път';
            search.setAttribute('aria-label', search.placeholder);
            search.setAttribute('aria-controls', select.id);
            select.before(search);
            const options = [...select.options];
            function filter() {
                const text = search.value.trim().toLocaleLowerCase('bg-BG');
                const selected = select.value;
                const shown = options.filter(option => option.value === selected || option.text.toLocaleLowerCase('bg-BG').includes(text));
                select.replaceChildren(...shown);
                if (text) select.size = Math.max(2, Math.min(shown.length, 6));
                else select.removeAttribute('size');
                select.value = selected;
            }
            search.addEventListener('input', filter);
            select.addEventListener('change', () => {
                search.value = '';
                filter();
            });
        }
    }

    searchableChoices(document);
    if (typeof HTMLDialogElement === 'undefined') return;
    document.addEventListener('partner-editor-loaded', event => searchableChoices(event.target));

    const termsOwners = new WeakMap();

    function createDrawer(termsLink) {
        const drawer = document.createElement('dialog');
        drawer.className = 'client-drawer';
        if (termsLink) {
            drawer.classList.add('client-terms-dialog');
            termsOwners.set(drawer, termsLink);
        }
        const header = document.createElement('header');
        const title = document.createElement('h2');
        const close = document.createElement('button');
        close.type = 'button';
        close.className = 'btn-close';
        close.setAttribute('aria-label', 'Затвори');
        close.addEventListener('click', () => drawer.close());
        header.append(title, close);
        const body = document.createElement('div');
        body.className = 'client-drawer-body';
        drawer.append(header, body);
        drawer.addEventListener('close', () => drawer.remove());
        drawer.addEventListener('cancel', event => {
            if (drawer.inert) event.preventDefault();
        });
        drawer.addEventListener('click', event => {
            if (event.target !== drawer || drawer.inert) return;
            const rect = drawer.getBoundingClientRect();
            if (event.clientX < rect.left || event.clientX > rect.right ||
                event.clientY < rect.top || event.clientY > rect.bottom) drawer.close();
        });
        document.querySelector('.admin-main').append(drawer);
        return drawer;
    }

    async function readPage(url, options = {}) {
        const response = await fetch(url, { cache: 'no-store', mode: 'same-origin', ...options });
        if (!response.ok) throw new Error('Page unavailable');
        const doc = new DOMParser().parseFromString(await response.text(), 'text/html');
        const content = doc.querySelector('[data-client-page]');
        if (!content) throw new Error('Missing client panel');
        content.prepend(...doc.querySelectorAll('main > .alert[role="alert"]'));
        return content;
    }

    function display(drawer, content) {
        drawer.querySelector('header h2').textContent = content.dataset.clientPage;
        drawer.setAttribute('aria-label', content.dataset.clientPage);
        drawer.querySelector('.client-drawer-body').replaceChildren(content);
        searchableChoices(drawer);
        if (!drawer.open) drawer.showModal();
        drawer.scrollTop = 0;
        const target = content.querySelector('.input-validation-error, .validation-summary-errors, [name="DeferredPaymentDays"]');
        (target || drawer.querySelector('header button')).focus({ preventScroll: true });
        if (target) target.scrollIntoView({ block: 'nearest' });
    }

    let latest = 0;
    document.addEventListener('click', async event => {
        if (event.defaultPrevented || event.ctrlKey || event.metaKey || event.shiftKey || event.altKey || event.button !== 0) return;
        const link = event.target.closest('a[data-client-drawer], a[data-cancel-client], a[data-accounts-page]');
        if (!link || link.origin !== location.origin) return;
        const owner = link.closest('.client-drawer');
        if (link.hasAttribute('data-cancel-client')) {
            if (owner) {
                event.preventDefault();
                owner.close();
            }
            return;
        }
        event.preventDefault();
        const id = ++latest;
        link.setAttribute('aria-busy', 'true');
        try {
            const content = await readPage(link.href);
            if (id !== latest || !link.isConnected) return;
            if (link.hasAttribute('data-accounts-page')) {
                // Keep all unsaved partner fields when paging through linked profiles.
                const accounts = link.closest('[aria-labelledby="linked-accounts-title"]');
                const updated = content.querySelector('[aria-labelledby="linked-accounts-title"]');
                if (!accounts || !updated) throw new Error('Missing accounts');
                updated.open = true;
                accounts.replaceWith(updated);
                updated.scrollIntoView({ block: 'nearest' });
                return;
            }
            // Both invitations and payment terms have independent save actions.
            // Keep the partner form and its current draft mounted underneath.
            const terms = link.hasAttribute('data-terms-trigger');
            if (terms && content.dataset.termsForm !== link.dataset.termsTrigger) throw new Error('Wrong partner');
            const drawer = terms ? createDrawer(link) : owner && !link.hasAttribute('data-invite') ? owner : createDrawer();
            display(drawer, content);
        } catch {
            if (id === latest && link.isConnected) location.assign(link.href);
        } finally {
            link.removeAttribute('aria-busy');
        }
    });

    function applyTerms(link, content, previousVersion) {
        const partner = link.closest('[data-client-page]');
        if (!partner || link.dataset.termsTrigger !== content.dataset.termsSaved) throw new Error('Wrong partner');
        const previous = partner.querySelector('[data-partner-edit] [name="RowVersion"]');
        // Never advance an already stale draft past a third party's changes.
        if (previous && previous.value === previousVersion) previous.value = content.dataset.version;
        link.querySelector('[data-terms-summary]')?.replaceWith(content.querySelector('[data-terms-summary]'));
        partner.querySelector('[data-terms-feedback]').textContent = content.querySelector('[data-terms-message]').textContent;
    }

    document.addEventListener('submit', async event => {
        const form = event.target;
        const drawer = form.closest('.client-drawer');
        if (!drawer || event.defaultPrevented) return;
        const terms = termsOwners.get(drawer);
        if (!terms && !form.closest('[data-invitations]')) return;
        event.preventDefault();
        if (drawer.inert) return;
        const data = new FormData(form);
        if (terms) data.set('popup', 'true');
        drawer.inert = true;
        try {
            const content = await readPage(form.action, { method: 'POST', body: data });
            if (!drawer.open) return;
            drawer.inert = false;
            if (terms && content.hasAttribute('data-terms-saved')) {
                applyTerms(terms, content, data.get('Version'));
                drawer.close();
                terms.focus({ preventScroll: true });
                return;
            }
            if (terms && content.dataset.termsForm !== terms.dataset.termsTrigger) throw new Error('Wrong partner');
            display(drawer, content);
        } catch {
            // Never replay an operation if we cannot confirm whether it succeeded.
            const error = document.createElement('p');
            error.className = 'alert alert-warning';
            error.setAttribute('role', 'alert');
            error.textContent = terms
                ? 'Не успяхме да потвърдим записа. Отворете условията отново, за да проверите стойностите.'
                : 'Не успяхме да потвърдим резултата. Презаредете поканите преди нов опит.';
            form.replaceWith(error);
            error.scrollIntoView({ block: 'nearest' });
        } finally {
            drawer.inert = false;
        }
    });
})();
