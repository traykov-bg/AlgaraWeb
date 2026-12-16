(() => {
    'use strict';
    document.addEventListener('admin:editor', event => window.algaraClientTime?.render(event.detail.root));
    const form = document.querySelector('[data-work-filters]');
    const results = document.querySelector('[data-work-results]');
    if (!form || !results) return;

    // Leave the form mounted so typing and keyboard focus survive page and count updates.
    let pending, timer;
    function cancel() {
        clearTimeout(timer);
        pending?.abort();
        results.removeAttribute('aria-busy');
    }
    async function refresh() {
        cancel();
        const url = new URL(form.action, location.href);
        url.search = new URLSearchParams(new FormData(form)).toString();
        const controller = new AbortController();
        pending = controller;
        results.setAttribute('aria-busy', 'true');
        try {
            const response = await fetch(url, { signal: controller.signal, cache: 'no-store' });
            if (!response.ok || response.redirected) throw new Error();
            const doc = new DOMParser().parseFromString(await response.text(), 'text/html');
            const next = doc.querySelector('[data-work-results]');
            if (!next) throw new Error();
            if (controller.signal.aborted) return;
            results.replaceChildren(...next.childNodes);
            window.algaraClientTime?.render(results);
            history.replaceState(null, '', url);
        } catch {
            if (!controller.signal.aborted) location.assign(url.href);
        } finally {
            if (pending === controller) results.removeAttribute('aria-busy');
        }
    }
    form.addEventListener('submit', event => { event.preventDefault(); refresh(); });
    form.addEventListener('change', event => { if (event.target.matches('select')) refresh(); });
    form.addEventListener('input', event => {
        if (!event.target.matches('input[type="search"]')) return;
        cancel();
        if (!event.isComposing) timer = setTimeout(refresh, 350);
    });
})();
