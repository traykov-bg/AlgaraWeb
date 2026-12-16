(() => {
    'use strict';
    const filter = document.querySelector('#mn-filters');
    if (!filter) return;
    const en = document.documentElement.lang === 'en';
    const results = document.querySelector('[data-money-results]');
    const query = form => {
        const url = new URL(form.action);
        url.search = new URLSearchParams(new FormData(form));
        return url;
    };
    const load = async (url, signal) => {
        const response = await fetch(url, { signal, mode: 'same-origin', cache: 'no-store' });
        if (!response.ok || response.redirected) throw Error();
        const doc = new DOMParser().parseFromString(await response.text(), 'text/html');
        if (!doc.querySelector('[data-money-results]')) throw Error();
        return doc;
    };

    let pending, timer;
    const refresh = async (url, focus) => {
        clearTimeout(timer);
        pending?.abort();
        const request = pending = new AbortController();
        results.setAttribute('aria-busy', 'true');
        try {
            const doc = await load(url, request.signal);
            if (request.signal.aborted) return;
            const updated = doc.querySelector('[data-money-results]');
            const nav = document.querySelector('[data-money-nav]');
            nav.replaceChildren(...doc.querySelector('[data-money-nav]').childNodes);
            filter.querySelectorAll('[data-valmsg-for]').forEach(label => {
                const key = label.getAttribute('data-valmsg-for');
                const message = doc.querySelector(`[data-valmsg-for="${key}"]`);
                if (message) label.replaceWith(message);
            });
            results.replaceChildren(...updated.childNodes);
            history.replaceState(history.state, '', url);
            if (focus) results.querySelector(focus)?.focus();
        } catch {
            if (!request.signal.aborted) location.assign(url);
        } finally {
            if (pending === request) results.removeAttribute('aria-busy');
        }
    };
    filter.dataset.live = '';
    filter.addEventListener('submit', event => {
        event.preventDefault();
        refresh(query(filter), '[data-money-range]');
    });
    filter.addEventListener('input', event => {
        if (event.isComposing) return;
        clearTimeout(timer);
        pending?.abort();
        timer = setTimeout(() => refresh(query(filter)), event.target.tagName === 'SELECT' ? 0 : 320);
    });
    results.addEventListener('change', event => {
        if (event.target.matches('[data-money-size]')) refresh(query(filter), '[data-money-size]');
    });
    results.addEventListener('click', event => {
        const link = event.target.closest('.mn-pager a');
        if (!link || event.button || event.ctrlKey || event.metaKey || event.altKey || event.shiftKey) return;
        event.preventDefault();
        refresh(link.href, '[data-money-range]');
    });

    // Reuse the authorized order report. Only the first page of matches is requested.
    const lookup = document.querySelector('[data-money-lookup]');
    if (!lookup) return;
    const summary = lookup.closest('details').querySelector('summary');
    const matches = lookup.parentElement.querySelector('[data-money-matches]');
    const field = lookup.querySelector('input');
    field.type = 'search';
    field.required = false;
    field.maxLength = 200;
    lookup.querySelector('button').hidden = true;
    let previous, delay;
    const search = async () => {
        clearTimeout(delay);
        previous?.abort();
        const request = previous = new AbortController();
        const url = new URL(lookup.dataset.moneyLookup, location.href);
        url.searchParams.set('state', 'All');
        url.searchParams.set('search', field.value);
        matches.textContent = en ? 'Loading…' : 'Зареждане…';
        try {
            const doc = await load(url, request.signal);
            if (request.signal.aborted) return;
            const links = Array.from(doc.querySelectorAll('[data-money-results] a.mn-line'));
            matches.textContent = links.length ? '' : en ? 'No matching orders.' : 'Няма намерени поръчки.';
            links.forEach(row => {
                const link = document.createElement('a');
                const href = new URL(row.getAttribute('href'), location.href);
                href.searchParams.set('entry', '1');
                link.href = href.href;
                link.dataset.adminOpen = 'drawer';
                link.append(row.children[0], row.children[4]);
                matches.append(link);
            });
        } catch {
            if (!request.signal.aborted) matches.textContent = en ? 'Search failed. Try again.' : 'Неуспешно търсене. Опитайте отново.';
        }
    };
    summary.addEventListener('click', () => { field.value = ''; search(); });
    lookup.addEventListener('submit', event => { event.preventDefault(); search(); });
    field.addEventListener('input', () => {
        clearTimeout(delay);
        previous?.abort();
        delay = setTimeout(search, 260);
    });
})();
