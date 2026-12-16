(() => {
    'use strict';
    const board = document.querySelector('.schedule-board');
    if (!board) return;
    board.addEventListener('change', ({ target }) => {
        if (target.id === 'calendar-date' && target.value && target.checkValidity()) target.form.requestSubmit();
    });

    const search = board.querySelector('#backlog-search');
    const queue = board.querySelector('[data-schedule-results]');
    let timer, pending;
    search.addEventListener('input', event => {
        clearTimeout(timer);
        pending?.abort();
        queue.removeAttribute('aria-busy');
        if (event.isComposing) return;
        timer = setTimeout(async () => {
            const request = pending = new AbortController();
            const url = new URL(search.form.action);
            url.search = new URLSearchParams(new FormData(search.form));
            queue.setAttribute('aria-busy', 'true');
            try {
                const response = await fetch(url, { signal: request.signal, mode: 'same-origin', cache: 'no-store' });
                if (!response.ok || response.redirected) throw new Error();
                const doc = new DOMParser().parseFromString(await response.text(), 'text/html');
                if (request.signal.aborted) return;
                const next = doc.querySelector('[data-schedule-results]');
                if (!next) throw new Error();
                // Refresh counts and the calendar's search parameters without losing focus.
                for (const selector of ['.schedule-tabs', '[aria-labelledby="calendar-title"]'])
                    board.querySelector(selector).replaceWith(doc.querySelector(selector));
                queue.replaceChildren(...next.childNodes);
                history.replaceState(null, '', url.href);
            } catch {
                if (!request.signal.aborted) location.assign(url.href);
            } finally {
                if (!request.signal.aborted) queue.removeAttribute('aria-busy');
            }
        }, 300);
    });
})();
