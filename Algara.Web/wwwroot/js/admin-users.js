(() => {
    'use strict';

    const labels = {
        profile: 'Профил', addresses: 'Адреси', partners: 'Контрагенти', orders: 'Поръчки',
        notes: 'Бележки', access: 'Достъп', history: 'История'
    };

    // The full dossier is also a standalone, server-rendered fallback. Only group
    // sections actually returned for this member of staff.
    function prepare(dossier, selected, roles) {
        const access = dossier.querySelector('.ca-overview');
        if (access) adminUserAccess.attach(dossier, access, roles);
        const tabs = document.createElement('div');
        tabs.className = 'client-tabs';
        tabs.setAttribute('role', 'tablist');
        tabs.setAttribute('aria-label', dossier.dataset.name ? 'Досие на ' + dossier.dataset.name : 'Раздели на досието');
        dossier.append(tabs);
        for (const [key, title] of Object.entries(labels)) {
            const sections = [...dossier.querySelectorAll('[data-account-tab="' + key + '"]')];
            if (key === 'access' && roles && !access) sections.unshift(roles);
            if (!sections.length) continue;
            const button = document.createElement('button');
            button.type = 'button';
            button.id = 'client-tab-' + key;
            button.textContent = title;
            const count = sections[0].dataset.count;
            if (count && count !== '0') {
                const badge = document.createElement('span');
                badge.textContent = count;
                button.append(badge);
            }
            button.setAttribute('role', 'tab');
            const panel = document.createElement('div');
            panel.id = 'client-panel-' + key;
            panel.dataset.panel = key;
            panel.tabIndex = 0;
            panel.setAttribute('role', 'tabpanel');
            panel.setAttribute('aria-labelledby', button.id);
            button.setAttribute('aria-controls', panel.id);
            if (key === 'history') {
                // Closing a long entry above the new one can move its summary off screen.
                panel.addEventListener('toggle', event => {
                    const entry = event.target;
                    if (entry.open && !panel.hidden && entry.getBoundingClientRect().top < 0)
                        entry.scrollIntoView({ block: 'start' });
                }, true);
            }
            panel.append(...sections);
            tabs.append(button);
            dossier.append(panel);
            button.addEventListener('click', () => select(button));
        }
        const buttons = [...tabs.children];
        function select(tab) {
            for (const button of buttons) {
                button.setAttribute('aria-selected', button === tab);
                button.tabIndex = button === tab ? 0 : -1;
                dossier.querySelector('#' + button.getAttribute('aria-controls')).hidden = button !== tab;
            }
        }
        tabs.addEventListener('keydown', event => {
            const index = buttons.indexOf(event.target);
            const next = { ArrowRight: index + 1, ArrowLeft: index - 1, Home: 0, End: buttons.length - 1 }[event.key];
            if (typeof next !== 'number') return;
            event.preventDefault();
            const button = buttons[(next + buttons.length) % buttons.length];
            select(button);
            button.focus();
        });
        const address = dossier.querySelector('#address-editor[data-adding="true"]');
        if (address && location.hash !== '#address-editor') address.hidden = true;
        select(buttons.find(button => button.id === 'client-tab-' + selected) || buttons[0]);
    }

    async function read(url, options = {}) {
        const response = await fetch(url, { cache: 'no-store', mode: 'same-origin', ...options });
        if (!response.ok) throw new Error('Dossier unavailable');
        return new DOMParser().parseFromString(await response.text(), 'text/html');
    }

    let current;
    function close() {
        if (!current) return;
        const { link, body, roles } = current;
        if (roles) body.after(roles);
        body.replaceChildren();
        body.hidden = true;
        link.setAttribute('aria-expanded', 'false');
        current = null;
    }

    function show(dossier, selected) {
        const { link, body, roles } = current;
        const row = link.closest('.client-user');
        const active = dossier.dataset.active === 'true';
        const locked = dossier.dataset.locked === 'true';
        link.textContent = dossier.dataset.name;
        row.querySelector('.client-avatar').textContent = dossier.dataset.name.trim().split(/\s+/).slice(0, 2)
            .map(word => Array.from(word)[0]).join('').toLocaleUpperCase('bg');
        row.querySelector('.client-contact small').textContent = dossier.dataset.phone || '';
        const status = row.querySelector('.client-user-row .client-status');
        status.textContent = locked ? 'Заключен' : active ? 'Активен' : 'Неактивен';
        status.classList.toggle('is-active', active && !locked);
        if (!active && roles) {
            roles.remove();
            current.roles = null;
        } else if (roles) roles.open = true;
        prepare(dossier, selected, active ? roles : null);
        body.replaceChildren(dossier);
    }

    const users = document.querySelector('[data-client-results]');
    users?.classList.add('client-enhanced');
    users?.addEventListener('client-refresh', close);
    users?.addEventListener('click', async event => {
        const link = event.target.closest('[data-open-user]');
        if (!link || !plainClick(event)) return;
        event.preventDefault();
        if (current?.saving) return;
        const same = current?.link === link;
        close();
        if (same) return;
        const body = document.getElementById(link.getAttribute('aria-controls'));
        const request = current = { link, body, roles: link.closest('.client-user').querySelector('.client-role-box') };
        link.setAttribute('aria-expanded', 'true');
        link.focus({ preventScroll: true });
        const row = link.closest('.client-user-row');
        const rect = row.getBoundingClientRect();
        if (rect.top < 80 || rect.bottom > innerHeight - 270) row.scrollIntoView({ block: 'start' });
        body.hidden = false;
        body.textContent = 'Зареждане на досието…';
        try {
            const page = await read(link.href);
            if (current !== request) return;
            const dossier = page.querySelector('[data-dossier]');
            if (dossier?.dataset.dossier !== link.dataset.openUser) throw new Error('No matching dossier');
            show(dossier, 'profile');
        } catch {
            if (current === request) location.assign(link.href);
        }
    });

    function plainClick(event) {
        return !event.defaultPrevented && !event.ctrlKey && !event.metaKey && !event.shiftKey && !event.altKey && event.button === 0;
    }

    // Only the small authorized choices list is fetched on keystrokes.
    let debounce;
    let searchRequest;
    function searchPartners(form, delay) {
        clearTimeout(debounce);
        searchRequest?.abort();
        const abort = searchRequest = new AbortController();
        const picker = form.closest('.client-link');
        const results = picker.querySelector('[data-partner-results]');
        picker.querySelector('[data-link-choice]').replaceChildren();
        results.textContent = 'Търсене…';
        debounce = setTimeout(async () => {
            if (!form.isConnected) return;
            const url = new URL(form.dataset.partnerSearch, location.href);
            url.search = new URLSearchParams(new FormData(form));
            try {
                const page = await read(url, { signal: abort.signal });
                if (abort.signal.aborted) return;
                const table = page.querySelector('[data-partner-results]');
                if (!table) throw new Error('Missing results');
                results.replaceWith(table);
            } catch {
                if (!abort.signal.aborted) results.textContent = 'Неуспешно зареждане. Опитайте отново с „Търси“.';
            }
        }, delay);
    }

    document.addEventListener('input', event => {
        if (event.target.name === 'partnerSearch' && event.target.form?.matches('[data-partner-search]'))
            searchPartners(event.target.form, 280);
    });

    document.addEventListener('keydown', event => {
        const picker = event.target.closest('.client-link');
        if (!picker || event.isComposing || event.altKey || event.ctrlKey || event.metaKey) return;
        const input = picker.querySelector('input[type="search"]');
        const choices = [...picker.querySelectorAll('.client-choice')];
        const index = choices.indexOf(event.target);
        if (event.target !== input && index < 0) return;
        if (event.key === 'Escape') {
            event.preventDefault();
            input.value = '';
            input.focus();
            searchPartners(input.form, 0);
        } else if (event.key === 'ArrowDown' || event.key === 'ArrowUp') {
            event.preventDefault();
            const next = index + (event.key === 'ArrowDown' ? 1 : -1);
            (next < 0 || !choices.length ? input : choices[Math.min(next, choices.length - 1)]).focus();
        }
    });

    // Paging or selecting an address/partner must not discard edits on other tabs.
    document.addEventListener('click', async event => {
        const link = event.target.closest('[data-panel] a[href]');
        if (!link || !plainClick(event)) return;
        const dossier = link.closest('[data-dossier]');
        if (!dossier || link.origin !== location.origin || link.pathname !== new URL(dossier.dataset.url, location.href).pathname) return;
        event.preventDefault();
        const panel = link.closest('[data-panel]');
        if (panel.inert || current?.saving) return;
        panel.inert = true;
        try {
            const page = await read(link.href);
            if (!panel.isConnected) return;
            const updated = page.querySelector('[data-dossier]');
            if (!updated || updated.dataset.dossier !== dossier.dataset.dossier) throw new Error();
            prepare(updated, panel.dataset.panel);
            const next = updated.querySelector('#' + panel.id);
            if (!next) throw new Error();
            if (panel.dataset.panel === 'notes') {
                const draft = panel.querySelector('form');
                if (draft) next.querySelector('form')?.replaceWith(draft);
            }
            if (link.hash === '#address-editor') next.querySelector('#address-editor')?.removeAttribute('hidden');
            const roles = panel.querySelector('.client-role-box');
            if (roles) next.prepend(roles);
            next.hidden = panel.hidden;
            panel.replaceWith(next);
            const errors = updated.querySelector('.validation-summary-errors');
            dossier.querySelector('[data-client-feedback]').replaceChildren(...(errors ? [errors] : []));
            if (!next.hidden) {
                const target = errors || (link.hash && document.getElementById(link.hash.slice(1))) || next;
                target.tabIndex = -1;
                target.focus({ preventScroll: true });
                target.scrollIntoView({ block: 'nearest' });
            }
        } catch {
            if (panel.isConnected) location.assign(link.href);
        }
    });

    // Refresh the directory's own role controls and security stamp after a change.
    // A user may no longer match the current status or staff filter.
    async function refreshRow(holder, notices) {
        const page = await read(location.href);
        const list = page.querySelector('[data-client-results]');
        if (!list) throw new Error();
        if (current !== holder) return false;
        notices.push(...page.querySelectorAll('main > .alert[role="alert"]'));
        const link = [...list.querySelectorAll('[data-open-user]')].find(a => a.dataset.openUser === holder.link.dataset.openUser);
        if (!link) {
            close();
            users.replaceChildren(...notices, ...list.children);
            return false;
        }
        const row = link.closest('.client-user');
        holder.roles?.remove();
        holder.roles = row.querySelector('.client-role-box');
        const summary = link.closest('.client-user-row');
        link.setAttribute('aria-expanded', 'true');
        holder.link.closest('.client-user-row').replaceWith(summary);
        holder.link = link;
        return true;
    }

    function showFailure(dossier, dialog, message) {
        const feedback = dialog?.querySelector('.ca-feedback') || dossier.querySelector('[data-client-feedback]');
        const warning = document.createElement('div');
        warning.className = 'alert alert-warning';
        warning.setAttribute('role', 'alert');
        warning.textContent = message;
        feedback.replaceChildren(warning);
        feedback.scrollIntoView({ block: 'nearest' });
    }

    document.addEventListener('submit', async event => {
        const form = event.target;
        const dossier = form.closest('[data-dossier]');
        if (!dossier || event.defaultPrevented) return;
        if (form.matches('[data-partner-search]')) {
            event.preventDefault();
            searchPartners(form, 0);
            return;
        }
        const action = event.submitter?.getAttribute('formaction') || form.action;
        const url = new URL(action, location.href);
        const holder = current;
        const role = holder && form.closest('.client-role-box');
        const dialog = form.closest('.ca-dialog');
        const state = dialog && adminUserAccess.capture(dossier);
        const assistance = state?.name === 'assist';
        if (form.method !== 'post' || url.origin !== location.origin ||
            (!role && !assistance && !url.pathname.startsWith(new URL(dossier.dataset.url, location.href).pathname + '/'))) return;
        event.preventDefault();
        if (dossier.inert) return;
        const selected = form.closest('[data-panel]').dataset.panel;
        const data = new FormData(form, event.submitter || undefined);
        if (holder) holder.saving = true;
        if (dialog) dialog.inert = true;
        dossier.inert = true;
        try {
            let page;
            const notices = [];
            if (role || assistance) {
                const response = await fetch(url, { method: 'POST', mode: 'same-origin', body: data,
                    headers: { 'X-Algara-Editor': 'user-access' } });
                if (assistance && response.status === 400) {
                    const error = new DOMParser().parseFromString(await response.text(), 'text/html');
                    showFailure(dossier, dialog, error.querySelector('main [role="alert"]')?.textContent ||
                        'Сесията не е започната. Проверете основанието и презаредете досието.');
                    return;
                }
                if (response.status !== 204) throw new Error();
                if (assistance) {
                    location.assign(response.headers.get('Location'));
                    return;
                }
                if (!await refreshRow(holder, notices)) return;
                page = await read(holder.link.href);
            } else {
                page = await read(url, { method: 'POST', body: data });
            }
            if (!dossier.isConnected || holder !== current) return;
            const updated = page.querySelector('[data-dossier]');
            if (!updated || updated.dataset.dossier !== dossier.dataset.dossier) throw new Error();
            const refreshRoles = ['restore', 'suspend', 'password'].includes(state?.name) ||
                (state?.name === 'sessions' && state.step === 'all');
            if (holder && refreshRoles &&
                !updated.querySelector('.validation-summary-errors') && !await refreshRow(holder, notices)) return;
            const feedback = updated.querySelector('[data-client-feedback]');
            feedback.append(...notices, ...page.querySelectorAll('main > .alert[role="alert"]'));
            // Keep unsaved profile/notes on the other tab only while that same form
            // remains authorized. Keep its original concurrency token with the draft.
            for (const selector of ['[data-profile-form]', '[data-account-tab="notes"] form']) {
                const draft = dossier.querySelector(selector);
                if (draft?.closest('[data-panel]').hidden && [...draft.elements].some(field =>
                    field.type !== 'hidden' && field.defaultValue !== undefined && field.defaultValue !== field.value)) {
                    updated.querySelector(selector)?.replaceWith(draft);
                }
            }
            dialog?.close();
            if (holder) show(updated, selected);
            else {
                prepare(updated, selected);
                dossier.replaceWith(updated);
            }
            if (state && adminUserAccess.resume(updated, state)) return;
            updated.scrollIntoView({ block: 'start' });
            updated.querySelector('[aria-selected="true"]')?.focus({ preventScroll: true });
        } catch {
            showFailure(dossier, dialog, 'Не успяхме да потвърдим резултата. Презаредете досието преди нов опит.');
        } finally {
            if (holder) holder.saving = false;
            if (dialog) dialog.inert = false;
            dossier.inert = false;
        }
    });

    const standalone = document.querySelector('[data-dossier]');
    if (standalone) {
        const query = new URLSearchParams(location.search);
        const failed = standalone.querySelector('[data-access-item][open]');
        const initial = failed || standalone.querySelector('.input-validation-error, #link-confirmation') ||
            document.getElementById(location.hash.slice(1));
        const page = [...query.keys()].find(key => key.endsWith('Page') || key === 'partnerSearch');
        const tab = { addressPage: 'addresses', partnerPage: 'partners', partnerSearch: 'partners', orderPage: 'orders', notePage: 'notes', historyPage: 'history' }[page];
        prepare(standalone, initial?.closest('[data-account-tab]')?.dataset.accountTab || tab);
        if (failed) adminUserAccess.resume(standalone);
    }
})();
