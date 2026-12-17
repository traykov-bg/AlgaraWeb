// The directory remains a normal GET form, including when a filtered URL is reopened.
(() => {
    'use strict';
    const form = document.querySelector('[data-client-search]');
    const results = document.querySelector('[data-client-results]');
    if (!form || !results) return;
    const move = form.closest('[data-partner-move]');
    const mode = move?.querySelector('[data-move-mode]');
    const showAll = form.elements.all;
    const tools = move?.querySelector('[data-group-tools]');
    let choice = showAll?.dataset.showAll;
    let treePosition, clearingPick;
    let lastQuery = form.elements.search.value.trim();

    // Both the main row and a site under its company can have the same ID.
    // Use the visible selection, including one restored by the editor.
    function selectedRow() {
        return [...results.querySelectorAll('[data-partner-link][aria-current="true"]')]
            .find(row => !row.closest('[hidden]'))?.dataset;
    }
    function revealPick() {
        if (!tools.hidden) return;
        if (!showAll.checked) return selectedRow();
        if (!form.elements.search.value.trim()) return clearingPick;
    }
    function restoreTreePage(params) {
        if (treePosition?.page > 1) params.set('page', treePosition.page);
        if (treePosition?.selected) {
            params.delete('search');
            params.delete('all');
        }
    }
    if (showAll) {
        // Submit only manual choices, including on Enter. An automatically
        // checked switch must not pin the list on the next keystroke.
        form.addEventListener('formdata', ({ formData }) => {
            if (choice) formData.set('all', choice);
            else formData.delete('all');
            const picked = revealPick();
            if (!picked) {
                if (tools.hidden && (!showAll.checked || (!form.elements.search.value.trim() && choice !== 'true')))
                    restoreTreePage(formData);
                return;
            }
            // Let the server locate the selected partner's own group and page.
            for (const key of ['search', 'all', 'groupN']) formData.delete(key);
            formData.set('partnerN', picked.partnerLink);
            // A site expanded under a company may not match the company's filters.
            if (picked.siteActive !== undefined) {
                if (formData.get('kind') === 'firm') formData.delete('kind');
                if (formData.get('active') !== picked.siteActive) formData.delete('active');
            }
        });
        form.addEventListener('submit', event => {
            if (!tools.hidden || mode?.checked) return;
            event.preventDefault();
            clearTimeout(timer);
            return refresh(formUrl(), ++revision);
        });
    }
    function formUrl() {
        const url = new URL(form.action);
        url.search = new URLSearchParams(new FormData(form));
        return url;
    }
    // Both toolbar controls belong to the form by ID, outside its DOM subtree.
    form.elements.kind?.addEventListener('input', search);
    showAll?.addEventListener('input', search);
    let timer;
    // Let in-flight requests finish without cancelling SQL on each keystroke.
    // Invalidate them immediately, including during the next debounce window.
    let revision = 0;
    form.addEventListener('input', search);
    function search(event) {
        if (event?.isComposing || mode?.checked) return;
        const query = form.elements.search.value.trim();
        if (showAll) {
            // While erasing text a wider result set can push the chosen row off
            // the first page. A switch click always uses the current selection.
            clearingPick = tools.hidden && event.target === form.elements.search && lastQuery && lastQuery.startsWith(query)
                ? selectedRow() ?? clearingPick : undefined;
            lastQuery = query;
            if (event.target === showAll) choice = String(showAll.checked);
            if (!query && choice === 'false') choice = '';
            // A pending view change must finish before a move can capture its rows.
            if (mode && (event?.target === showAll || (!!query && !choice))) mode.disabled = true;
        }
        const groupSearch = move?.querySelector('[data-group-search]');
        if (groupSearch?.value) {
            groupSearch.value = '';
            groupSearch.dispatchEvent(new Event('input'));
        }
        clearTimeout(timer);
        const current = ++revision;
        for (const link of form.querySelectorAll('.client-switch a')) {
            const href = new URL(link.href);
            if (query) href.searchParams.set('search', query);
            else href.searchParams.delete('search');
            link.href = href.href;
        }
        timer = setTimeout(() => {
            if (mode?.checked) return;
            return refresh(formUrl(), current);
        }, showAll && event?.target === showAll ? 0 : 280);
    }

    // Both a search result and a site's owner can belong to another group or
    // page. Navigate in place so the editor can keep unsaved changes.
    move?.addEventListener('click', event => {
        if (event.defaultPrevented || event.button !== 0 || event.ctrlKey || event.metaKey ||
            event.shiftKey || event.altKey || mode?.checked) return;
        if (tools?.hidden) {
            const pager = event.target.closest('a[data-move-page]');
            const clear = event.target.closest('a[data-clear-partner-filters]');
            if (pager || clear) {
                event.preventDefault();
                clearTimeout(timer);
                const url = new URL((pager || clear).href);
                if (clear) {
                    const selected = selectedRow() ?? clearingPick;
                    if (selected) {
                        url.search = '';
                        url.searchParams.set('partnerN', selected.partnerLink);
                    } else if (!url.searchParams.has('all')) restoreTreePage(url.searchParams);
                }
                clearingPick = undefined;
                return refresh(url, ++revision, { resetFilters: !!clear });
            }
            if (event.target.closest('a[data-partner-link], [data-sites-toggle]')) clearingPick = undefined;
        }
        const link = event.target.closest('a[data-partner-owner]');
        if (!link || link.origin !== location.origin) return;
        event.preventDefault();
        clearTimeout(timer);
        return refresh(new URL(link.href), ++revision, { owner: link.dataset.partnerOwner });
    });

    function syncView(source, list, target, clearFilters) {
        const incoming = source.querySelector('[data-show-all]');
        const all = incoming.checked;
        if (!tools.hidden && all) {
            treePosition = {
                selected: selectedRow()?.partnerLink,
                expanded: results.querySelector('[data-sites-toggle][aria-expanded="true"]')?.dataset.sitesToggle,
                page: results.querySelector('[data-directory-page]')?.dataset.directoryPage
            };
        }
        const previous = tools.hidden && !all && !target ? treePosition ?? {} : null;
        const hiddenGroup = previous && move.querySelector('[data-tree-link][aria-current="page"]')?.closest('[data-group][hidden]');
        if (target || hiddenGroup) {
            const group = source.querySelector('[data-tree-link][aria-current="page"]')?.closest('[data-group]');
            const id = group?.dataset.group;
            if (!id || !move.querySelector(`[data-group="${id}"]`) ||
                (target && !list.querySelector(`[data-partner-item="${target}"]`))) throw new Error();
            move.querySelector('[data-partner-tree]').dispatchEvent(new CustomEvent('partner-reveal', { detail: id }));
        }
        if (target || previous?.selected || clearFilters) {
            form.elements.kind.value = source.querySelector('[data-partner-kind]').value;
            form.replaceChildren(...source.querySelector('[data-client-search]').children);
            lastQuery = form.elements.search.value.trim();
        } else if (tools.hidden !== all) {
            // Keep the active search input, its untrimmed text and its caret.
            form.querySelector('[data-group-filters]').replaceChildren(...source.querySelector('[data-group-filters]').children);
        }
        choice = showAll.dataset.showAll = incoming.dataset.showAll;
        showAll.checked = tools.hidden = all;
        if (!all) treePosition = clearingPick = undefined;
        return previous;
    }

    async function refresh(url, current, { owner, resetFilters = false } = {}) {
        const target = owner || (showAll && url.searchParams.get('partnerN'));
        if (showAll) results.inert = !!target;
        results.setAttribute('aria-busy', 'true');
        try {
            const response = await fetch(url, {
                headers: { 'X-Algara-Directory': 'results' }, mode: 'same-origin', cache: 'no-store'
            });
            if (!response.ok) throw new Error();
            const html = await response.text();
            if (current !== revision || mode?.checked) return;
            const page = new DOMParser().parseFromString(html, 'text/html');
            const list = page.querySelector('[data-client-results]');
            if (!list) throw new Error();
            let previous;
            if (move) {
                const source = page.querySelector('[data-partner-move]');
                if (!source) throw new Error();
                if (showAll) previous = syncView(source, list, target, resetFilters);
                move.dataset.moveScope = source.dataset.moveScope;
                // The server already includes filtered matches from every subgroup in each total.
                const counts = new Map(Array.from(source.querySelectorAll('[data-group]'),
                    row => [row.dataset.group, row.querySelector('.partner-tree-count').textContent]));
                for (const row of move.querySelectorAll('[data-group]')) {
                    row.querySelector('.partner-tree-count').textContent = counts.get(row.dataset.group) ?? '0';
                }
                for (const link of move.querySelectorAll('[data-tree-link]')) {
                    const href = new URL(link.href);
                    for (const key of ['search', 'companyPartnerN', 'kind', 'active', 'includeChildren']) {
                        const value = url.searchParams.get(key);
                        if (value) href.searchParams.set(key, value);
                        else href.searchParams.delete(key);
                    }
                    link.href = href.href;
                }
            }
            history.replaceState(null, '', url.href);
            results.hidden = list.hidden;
            results.replaceChildren(...list.children);
            if (showAll) results.inert = false;
            results.dispatchEvent(target || previous
                ? new CustomEvent('client-refresh', { bubbles: true, detail: { target, owner, previous } })
                : new Event('client-refresh', { bubbles: true }));
        } catch {
            if (current === revision && !mode?.checked) {
                if (target) {
                    // A concurrently created group may be missing from the old tree.
                    location.assign(url.href);
                    return;
                }
                if (showAll) {
                    showAll.checked = tools.hidden;
                    choice = showAll.dataset.showAll;
                }
                const warning = document.createElement('p');
                warning.setAttribute('role', 'alert');
                warning.textContent = 'Грешка при търсенето. Натиснете Enter за повторен опит.';
                results.hidden = false;
                results.replaceChildren(warning);
                results.dispatchEvent(new Event('client-refresh', { bubbles: true }));
            }
        } finally {
            if (current === revision) {
                if (showAll) results.inert = false;
                results.removeAttribute('aria-busy');
            }
        }
    }
})();
