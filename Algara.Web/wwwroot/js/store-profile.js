(function () {
    'use strict';
    const root = document.querySelector('.prAccount');
    if (!root) return;

    const menu = root.querySelector('.prMobile');
    if (menu) {
        menu.hidden = false;
        const isOpen = () => menu.getAttribute('aria-expanded') === 'true';
        menu.addEventListener('click', () => menu.setAttribute('aria-expanded', String(!isOpen())));
        root.addEventListener('keydown', event => {
            if (event.key === 'Escape' && isOpen()) {
                menu.setAttribute('aria-expanded', 'false');
                menu.focus();
            }
        });
    }

    function unavailable(image) {
        if (!image.matches('img.prThumb')) return;
        const fallback = image.nextElementSibling;
        if (!fallback?.classList.contains('prNoPhoto')) return;
        image.hidden = true;
        fallback.hidden = false;
    }
    function checkImages(container) {
        container.querySelectorAll('img.prThumb').forEach(image => {
            if (image.complete && !image.naturalWidth) unavailable(image);
        });
    }
    root.addEventListener('error', event => unavailable(event.target), true);
    checkImages(root);

    const photos = root.querySelector('.prPhotos');
    if (photos) {
        const key = 'algara.profile.photos';
        function showPhotos(show) {
            root.classList.toggle('prPlain', !show);
            photos.setAttribute('aria-checked', String(show));
        }
        try { showPhotos(sessionStorage.getItem(key) !== 'false'); } catch { showPhotos(true); }
        photos.hidden = false;
        photos.addEventListener('click', () => {
            const show = photos.getAttribute('aria-checked') !== 'true';
            showPhotos(show);
            try { sessionStorage.setItem(key, String(show)); } catch { /* Storage is optional. */ }
        });
    }

    const form = root.querySelector('#prSearchForm');
    if (!form) return;
    root.querySelector('#orderScope')?.addEventListener('change', () => {
        form.elements.orderFilter.value = 'all';
        form.requestSubmit();
    });

    // Enter, the search button and page links always work as regular GET requests.
    if (!window.fetch || !window.AbortController) return;
    const field = form.elements.orderSearch;
    let results = root.querySelector('#prResults');
    let timer, pending;
    function cancel() {
        clearTimeout(timer);
        pending?.abort();
        results.removeAttribute('aria-busy');
    }
    async function search() {
        pending = new AbortController();
        const signal = pending.signal;
        results.setAttribute('aria-busy', 'true');
        try {
            const url = new URL(form.action, location.href);
            url.search = new URLSearchParams(new FormData(form)).toString();
            const response = await fetch(url, {
                headers: { 'X-Profile-Orders': '1' }, cache: 'no-store', mode: 'same-origin', signal
            });
            if (!response.ok || response.redirected) throw new Error('Profile unavailable');
            const html = await response.text();
            if (signal.aborted) return;
            const next = new DOMParser().parseFromString(html, 'text/html').getElementById('prResults');
            if (!next) throw new Error('Missing order list');
            results.replaceWith(next);
            results = next;
            window.algaraClientTime?.render(next);
            checkImages(next);
            history.replaceState(history.state, '', url);
            for (const field of document.querySelectorAll('.algara-language-selector input[name="returnUrl"]')) {
                field.value = url.pathname + url.search;
            }
        } catch {
            if (!signal.aborted) form.requestSubmit();
        }
    }
    field.addEventListener('input', event => {
        cancel();
        if (!event.isComposing) timer = setTimeout(search, 300);
    });
    form.addEventListener('submit', cancel);
    window.addEventListener('pagehide', cancel);
}());
