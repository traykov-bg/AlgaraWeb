(() => {
    'use strict';

    // Without script the two normal controls post independently. With script one
    // selector changes both, never submitting a made-up company ID for a title.
    function companyChoice(form) {
        const select = form.querySelector('[data-company-choice]');
        const label = form.querySelector('[data-titular-choice]');
        if (!select || !label) return;
        const flag = label.querySelector('input[type="checkbox"]');
        const fields = form.querySelector('[data-company-fields]');
        const confirmation = form.querySelector('[data-confirm-removal]');
        const fixedStatus = form.querySelector('[data-title-status]');
        const country = fields.querySelector('[name="CountryCode"]');
        const name = select.name;
        label.hidden = true;
        select.add(new Option('Титуляр — този контрагент', 'self', flag.checked, flag.checked), 1);
        function update() {
            const titular = select.value === 'self';
            flag.checked = titular;
            select.name = titular ? '' : name;
            fields.hidden = fields.disabled = !titular;
            if (titular && !country.value) country.value = 'BG';
            country.required = titular;
            if (fixedStatus) {
                const active = form.querySelector('[type="checkbox"][name="IsActive"]');
                active.disabled = titular;
                fixedStatus.disabled = !titular;
                if (titular) active.checked = fixedStatus.value === 'true';
            }
            if (confirmation) {
                const check = confirmation.querySelector('input[type="checkbox"]');
                confirmation.hidden = check.disabled = titular;
                check.required = !titular;
                if (titular) check.checked = false;
            }
        }
        select.addEventListener('change', update);
        update();
    }

    function values(form) {
        // Ignore search helpers, antiforgery and the version that can change
        // independently after a successful payment-terms update.
        return JSON.stringify([...form.elements].filter(field =>
            field.name && field.type !== 'hidden' && !field.matches(':disabled')
        ).map(field => [field.name, field.type === 'checkbox' ? field.checked : field.value]));
    }

    function prepare(sheet) {
        const form = sheet.querySelector('[data-partner-edit]');
        if (!form) return;
        companyChoice(form);
        const initial = values(form);
        const save = form.querySelector('[type="submit"]');
        const dirty = form.querySelector('.partner-dirty');
        const order = sheet.querySelector('[data-partner-order]');
        const destination = order?.href;
        const invalid = !!form.querySelector('.validation-summary-errors');
        function update() {
            const changed = invalid || initial !== values(form);
            dirty.hidden = !changed;
            form.dataset.dirty = String(changed);
            save.disabled = !!sheet.dataset.partnerPage && !changed;
            if (order) {
                if (changed) {
                    order.removeAttribute('href');
                    order.setAttribute('aria-disabled', 'true');
                    order.title = 'Запишете промените преди нова поръчка.';
                } else {
                    order.href = destination;
                    order.removeAttribute('aria-disabled');
                    order.removeAttribute('title');
                }
            }
        }
        form.addEventListener('input', update);
        form.addEventListener('change', update);
        update();
    }

    const page = document.querySelector('[data-partner-move]');
    const standalone = document.querySelector('[data-partner-page]');
    if (standalone) prepare(standalone);
    document.addEventListener('partner-editor-open', event => prepare(event.target));
    // Detached drafts exist only while this directory stays open. Reattaching
    // the same form also preserves the original concurrency and antiforgery tokens.
    const drafts = new Map();
    const isDirty = sheet => !!sheet?.querySelector('[data-partner-edit][data-dirty="true"]');
    window.addEventListener('beforeunload', event => {
        if (drafts.size || isDirty(document)) {
            event.preventDefault();
            event.returnValue = true;
        }
    });
    document.addEventListener('submit', event => {
        if (event.target.matches('[data-partner-edit]') && !event.defaultPrevented) event.target.dataset.dirty = 'false';
    });
    if (!page) {
        standalone?.addEventListener('click', event => {
            if (event.target.closest('[data-discard-changes]') && !event.ctrlKey && !event.metaKey && !event.shiftKey)
                standalone.querySelector('[data-partner-edit]').dataset.dirty = 'false';
        });
        return;
    }

    const results = page.querySelector('[data-client-results]');
    const panel = page.querySelector('[data-partner-panel]');
    const mode = page.querySelector('[data-move-mode]');
    const showAll = page.querySelector('[data-show-all]');
    const groupLink = () => showAll?.checked ? null : page.querySelector('[data-tree-link][aria-current="page"]');
    let groupsOnly = results.hidden;
    let request, currentKey, openingPartner;
    let expanded = '';
    // Keep a return from order creation on the selected row without adding a
    // browser history step for every click. Drafts are deliberately not stored.
    function rememberSelection() {
        const selected = panel.querySelector('[data-partner-page]')?.dataset.partnerPage;
        const state = { ...history.state, partnerDirectory: { selected, expanded } };
        history.replaceState(state, '');
    }
    function markCurrent() {
        const partner = openingPartner ?? panel.querySelector('[data-partner-page]')?.dataset.partnerPage;
        for (const link of results.querySelectorAll('[data-partner-link]')) {
            if (partner && partner === link.dataset.partnerLink) link.setAttribute('aria-current', 'true');
            else link.removeAttribute('aria-current');
        }
    }
    function renderBranches() {
        for (const toggle of results.querySelectorAll('[data-sites-toggle]')) {
            const open = expanded === toggle.dataset.sitesToggle;
            toggle.hidden = !!mode?.checked;
            toggle.setAttribute('aria-expanded', String(open));
            document.getElementById(toggle.getAttribute('aria-controls')).hidden = !open;
        }
        // A site can already be on this page as a member of its own group.
        // Show it once when expanded. Only original rows participate in moves.
        for (const item of results.querySelectorAll('[data-owner]')) {
            item.hidden = !!expanded && item.dataset.owner === expanded;
        }
        markCurrent();
    }
    function placeResults() {
        expanded = '';
        const moving = !!mode?.checked;
        // The initial catalog keeps the global rows available for bulk moves only.
        results.hidden = !moving && groupsOnly;
        page.querySelector('[data-partner-kind]').disabled = moving;
        if (showAll) showAll.disabled = moving;
        if (moving) {
            panel.before(results);
            panel.hidden = true;
        } else {
            const group = groupLink()?.closest('[data-group]');
            (group || page.querySelector('[data-all-slot]')).append(results);
            panel.hidden = false;
        }
        renderBranches();
    }
    function remember(discard) {
        const sheet = panel.querySelector('[data-partner-page]');
        if (!discard && isDirty(sheet)) drafts.set(currentKey, sheet);
    }
    async function open(link, focus, discard = false) {
        request?.abort();
        const abort = request = new AbortController();
        openingPartner = link.dataset.partnerLink;
        // A switch back to the tree may happen before the sheet has loaded.
        markCurrent();
        const url = new URL(link.href);
        const key = url.pathname + url.search;
        if (!discard && key === currentKey && isDirty(panel)) {
            openingPartner = undefined;
            panel.removeAttribute('aria-busy');
            panel.inert = false;
            markCurrent();
            rememberSelection();
            return;
        }
        const restored = !discard && drafts.get(key);
        panel.setAttribute('aria-busy', 'true');
        panel.inert = true;
        try {
            let sheet = restored;
            if (!sheet) {
                const response = await fetch(url, { signal: abort.signal, mode: 'same-origin', cache: 'no-store' });
                if (!response.ok) throw new Error();
                const doc = new DOMParser().parseFromString(await response.text(), 'text/html');
                sheet = doc.querySelector('[data-partner-page]');
                if (!sheet || (link.dataset.partnerLink && sheet.dataset.partnerPage !== link.dataset.partnerLink)) throw new Error();
            }
            if (abort.signal.aborted) return;
            remember(discard);
            drafts.delete(key);
            panel.replaceChildren(sheet);
            currentKey = key;
            if (!restored) {
                prepare(sheet);
                panel.dispatchEvent(new Event('partner-editor-loaded', { bubbles: true }));
            }
            markCurrent();
            rememberSelection();
            panel.inert = false;
            if (focus && link.isConnected) {
                const target = url.hash === '#partner-sites' ? sheet.querySelector('#partner-sites') : sheet.querySelector('h2');
                (target || panel).focus({ preventScroll: true });
                if (panel.getBoundingClientRect().top < 0 || panel.getBoundingClientRect().top > innerHeight / 2)
                    panel.scrollIntoView({ block: 'start' });
            }
        } catch {
            if (abort.signal.aborted) return;
            openingPartner = undefined;
            markCurrent();
            panel.querySelector('[data-load-error]')?.remove();
            const error = document.createElement('p');
            error.setAttribute('role', 'alert');
            error.dataset.loadError = '';
            error.className = 'alert alert-warning';
            const retry = document.createElement('a');
            retry.href = url.href;
            retry.textContent = 'Отвори отделно';
            error.append('Досието не можа да се зареди. ', retry);
            panel.prepend(error);
        } finally {
            if (!abort.signal.aborted) {
                openingPartner = undefined;
                panel.inert = false;
                panel.removeAttribute('aria-busy');
            }
        }
    }
    function clearSelection(discard = false) {
        request?.abort();
        openingPartner = undefined;
        remember(discard);
        currentKey = undefined;
        panel.inert = false;
        panel.removeAttribute('aria-busy');
        panel.replaceChildren();
        markCurrent();
        rememberSelection();
    }
    // Opening a group selects the folder. Only restore an explicitly selected
    // partner, and only while its row is still visible in the current results.
    function restoreSelection(wanted, show, focusRow = false) {
        expanded = [...results.querySelectorAll('[data-sites-toggle]')].some(item => item.dataset.sitesToggle === show) ? show : '';
        renderBranches();
        const link = wanted && !results.hidden && [...results.querySelectorAll('[data-partner-link]')]
            .find(item => item.dataset.partnerLink === wanted && !item.closest('[hidden]'));
        if (link) {
            if (focusRow) {
                link.focus({ preventScroll: true });
                link.scrollIntoView({ block: 'center' });
                // A search result may already have an open or loading editor.
                // Keep its draft and leave keyboard focus on the revealed row.
                if (openingPartner === wanted) return;
                if (!panel.inert && panel.querySelector('[data-partner-page]')?.dataset.partnerPage === wanted) {
                    rememberSelection();
                    return;
                }
            }
            open(link, false);
        } else {
            clearSelection();
            const group = focusRow && groupLink();
            if (group) {
                group.focus({ preventScroll: true });
                group.scrollIntoView({ block: 'nearest' });
            }
        }
    }
    page.addEventListener('click', event => {
        if (mode?.checked || event.defaultPrevented || event.ctrlKey || event.metaKey || event.shiftKey || event.altKey || event.button !== 0) return;
        const toggle = event.target.closest('[data-sites-toggle]');
        if (toggle) {
            expanded = expanded === toggle.dataset.sitesToggle ? '' : toggle.dataset.sitesToggle;
            renderBranches();
            const selected = [...results.querySelectorAll('[data-partner-link][aria-current]')];
            if (selected.length && selected.every(row => row.closest('[hidden]'))) clearSelection();
            else rememberSelection();
            return;
        }
        const link = event.target.closest('a[data-partner-link]');
        if (!link || link.origin !== location.origin) return;
        event.preventDefault();
        if (link.hasAttribute('data-discard-changes') && !link.dataset.partnerLink) {
            clearSelection(true);
            focusGroup();
            return;
        }
        open(link, true, link.hasAttribute('data-discard-changes'));
    });
    mode?.addEventListener('change', () => {
        placeResults();
        if (!mode.checked && !panel.firstElementChild) focusGroup();
    });
    results.addEventListener('client-refresh', event => {
        const owner = event.detail?.owner;
        const target = event.detail?.target ?? owner;
        const previous = event.detail?.previous;
        const show = expanded;
        groupsOnly = results.hidden;
        placeResults();
        if (target) restoreSelection(target, owner ?? '', true);
        else if (previous) restoreSelection(previous.selected, previous.expanded, true);
        else restoreSelection(openingPartner ?? panel.querySelector('[data-partner-page]')?.dataset.partnerPage, show);
    });
    function focusGroup() {
        const link = groupLink() || (showAll?.checked ? showAll : null);
        link?.focus({ preventScroll: true });
    }
    placeResults();
    if (!mode?.checked) {
        const selection = history.state?.partnerDirectory;
        const group = groupLink()?.closest('[data-group]');
        if (group) {
            const tree = page.querySelector('[data-partner-tree]');
            tree.scrollTop += group.getBoundingClientRect().top - tree.getBoundingClientRect().top;
        }
        const wanted = selection ? selection.selected : page.dataset.initialPartner;
        const direct = wanted && wanted === page.dataset.initialPartner && !new URL(location.href).searchParams.has('groupN');
        restoreSelection(wanted, selection?.expanded ?? (direct ? wanted : ''), direct);
        if (!wanted) focusGroup();
    }
})();
