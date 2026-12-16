// The directory remains a normal GET form, including when a filtered URL is reopened.
(() => {
    'use strict';
    const form = document.querySelector('[data-client-search]');
    const results = document.querySelector('[data-client-results]');
    if (!form || !results) return;
    const move = form.closest('[data-partner-move]');
    const mode = move?.querySelector('[data-move-mode]');
    let timer;
    let request;
    form.addEventListener('input', event => {
        if (event.isComposing || mode?.checked) return;
        clearTimeout(timer);
        request?.abort();
        const abort = request = new AbortController();
        const query = form.elements.search.value.trim();
        for (const link of form.querySelectorAll('.client-switch a')) {
            const href = new URL(link.href);
            if (query) href.searchParams.set('search', query);
            else href.searchParams.delete('search');
            link.href = href.href;
        }
        timer = setTimeout(async () => {
            if (mode?.checked) return;
            const url = new URL(form.action);
            url.search = new URLSearchParams(new FormData(form));
            results.setAttribute('aria-busy', 'true');
            try {
                const response = await fetch(url, { signal: abort.signal, mode: 'same-origin', cache: 'no-store' });
                if (!response.ok) throw new Error();
                const page = new DOMParser().parseFromString(await response.text(), 'text/html');
                if (abort.signal.aborted || mode?.checked) return;
                const list = page.querySelector('[data-client-results]');
                if (!list) throw new Error();
                if (move) {
                    const source = page.querySelector('[data-partner-move]');
                    if (!source) throw new Error();
                    move.dataset.moveScope = source.dataset.moveScope;
                    for (const link of move.querySelectorAll('.partner-groups a[data-move-source-link], [data-tree-link]')) {
                        const href = new URL(link.href);
                        for (const key of ['search', 'companyN', 'active', 'includeChildren']) {
                            const value = url.searchParams.get(key);
                            if (value) href.searchParams.set(key, value);
                            else href.searchParams.delete(key);
                        }
                        link.href = href.href;
                    }
                }
                results.replaceChildren(...list.children);
                results.dispatchEvent(new Event('client-refresh', { bubbles: true }));
                history.replaceState(null, '', url.href);
            } catch {
                if (!abort.signal.aborted && !mode?.checked) {
                    const warning = document.createElement('p');
                    warning.setAttribute('role', 'alert');
                    warning.textContent = 'Грешка при търсенето. Натиснете Enter за повторен опит.';
                    results.replaceChildren(warning);
                    results.dispatchEvent(new Event('client-refresh', { bubbles: true }));
                }
            } finally {
                if (!abort.signal.aborted) results.removeAttribute('aria-busy');
            }
        }, 280);
    });
})();
