(function () {
    'use strict';

    function prices(minText, maxText, ceiling) {
        const amount = (text, fallback) => {
            const value = text.trim().replace(',', '.');
            if (!value) return fallback;
            return /^\d+(?:\.\d{1,2})?$/.test(value) ? Number(value) : NaN;
        };
        const min = amount(minText, 0);
        const max = amount(maxText, ceiling);
        return min <= max && max <= ceiling ? { min, max } : null;
    }

    // Only the route and subcategory come from the clicked category link.
    // Include any inputs changed while a previous update was in flight.
    function filterUrl(formAction, values, range, category) {
        const url = new URL(category || formAction);
        const sub = url.searchParams.get('sub');
        const params = new URLSearchParams(values);
        if (category) {
            if (sub) params.set('sub', sub);
            else params.delete('sub');
        }
        for (const [key, value] of [['minPrice', range.min], ['maxPrice', range.max]]) {
            if (!params.get(key)?.trim()) params.delete(key);
            else params.set(key, String(value));
        }
        if (params.get('sort') === 'newest') params.delete('sort');
        if (params.get('pageSize') === '20') params.delete('pageSize');
        params.delete('page');
        url.search = params.toString();
        return url;
    }

    if (typeof module !== 'undefined') module.exports = { prices, filterUrl };
    if (typeof document === 'undefined') return;

    const root = document.getElementById('catalogRoot');
    if (!root || !window.fetch || !window.AbortController || !window.HTMLDialogElement) return;
    const find = selector => root.querySelector(selector);
    const drawer = find('#catalogDrawer');
    const apply = find('#catalogApply');
    const reset = find('#catalogDrawerReset');
    const preview = find('#catalogPreview');
    const mobile = matchMedia('(max-width: 900px)');
    const titleSuffix = document.title.slice(find('#catalogBody').dataset.title.length);
    let originalForm;
    let pending;
    let draftCategory;

    function cancelRequest() {
        pending?.abort();
        pending = null;
        root.removeAttribute('aria-busy');
    }

    function updateTrack() {
        const low = find('#catalogLow');
        const high = find('#catalogHigh');
        const track = low.parentElement;
        track.style.setProperty('--lo', low.valueAsNumber / Number(low.max) * 100 + '%');
        track.style.setProperty('--hi', high.valueAsNumber / Number(high.max) * 100 + '%');
        low.style.zIndex = low.value === low.max ? '1' : '';
    }

    function readPrices() {
        const low = find('#catalogLow');
        const range = prices(find('#minPrice').value, find('#maxPrice').value, Number(low.max));
        find('#catalogPriceError').hidden = !!range;
        if (drawer.open) apply.disabled = !range;
        if (range) {
            low.value = range.min;
            find('#catalogHigh').value = range.max;
            updateTrack();
        }
        return range;
    }

    function initializeControls() {
        readPrices();
        const form = find('#catalogFilters');
        apply.textContent = form.dataset.show;
        reset.href = form.dataset.reset;
        root.querySelectorAll('[data-catalog-card]').forEach(card => card.setAttribute('aria-haspopup', 'dialog'));
        root.querySelectorAll('.catalog-picture img').forEach(img => {
            if (img.complete && !img.naturalWidth) img.hidden = true;
        });
    }

    function openFilters() {
        cancelRequest();
        draftCategory = null;
        originalForm = find('#catalogFilters');
        const copy = originalForm.cloneNode(true);
        originalForm.remove();
        drawer.insertBefore(copy, find('.catalog-dialogActions'));
        drawer.showModal();
        drawer.scrollTop = 0;
        initializeControls();
    }

    function closeFilters() {
        if (!originalForm) return;
        cancelRequest();
        draftCategory = null;
        find('#catalogFilters').remove();
        find('#catalogRail').prepend(originalForm);
        originalForm = null;
        drawer.close();
    }

    function quickView(card) {
        const part = selector => preview.querySelector(selector);
        for (const selector of ['.catalog-picture', '.catalog-byline', '.catalog-price', '.catalog-stock']) {
            const copy = card.querySelector(selector).cloneNode(true);
            copy.querySelector('.catalog-quick')?.remove();
            part(selector).replaceWith(copy);
        }
        part('#catalogDetail').href = card.href;
        part('#catalogModelName').textContent = card.querySelector('.catalog-model').textContent;
        const summary = part('#catalogSummary');
        summary.textContent = card.querySelector('.catalog-description')?.textContent || '';
        summary.hidden = !summary.textContent;
        const note = part('.catalog-promoNote');
        note.textContent = [card.querySelector('.catalog-note')?.textContent, card.dataset.note].filter(Boolean).join('\n');
        note.hidden = !note.textContent;
        const related = part('.catalog-related');
        related.hidden = !card.dataset.related;
        related.href = card.dataset.related || '';
        related.textContent = card.dataset.group || '';
        preview.showModal();
        preview.scrollTop = 0;
    }

    function syncLocation(url, push) {
        if (push && url.href !== location.href) history.pushState(null, '', url);
        const body = find('#catalogBody');
        document.title = body.dataset.title + titleSuffix;
        const search = document.getElementById('algaraSearchInput');
        if (search && document.activeElement !== search) search.value = body.dataset.query;
        for (const input of document.querySelectorAll('.algara-language-selector input[name="returnUrl"], #loginModal input[name="returnUrl"]')) {
            input.value = url.pathname + url.search;
        }
        find('#catalogStatus').textContent = find('#catalogCount').textContent;
    }

    // A mobile draft requests just counts and filter links. Only Apply changes the results and URL.
    async function refresh(url, { focus, top = false, push = true } = {}) {
        if (url.origin !== location.origin) return;
        cancelRequest();
        const draft = drawer.open;
        const request = pending = new AbortController();
        const selector = draft ? '#catalogFilters' : '#catalogBody';
        root.setAttribute('aria-busy', 'true');
        if (draft) apply.textContent = apply.dataset.loading;
        try {
            const response = await fetch(url, {
                headers: { 'X-Algara-Catalog': draft ? 'filters' : 'results' },
                signal: request.signal, mode: 'same-origin'
            });
            if (!response.ok || response.redirected) throw new Error('Catalog response unavailable');
            const template = document.createElement('template');
            template.innerHTML = await response.text();
            if (request !== pending) return;
            const replacement = template.content.firstElementChild;
            if (!replacement?.matches(selector)) throw new Error('Unexpected catalog response');

            const current = find(selector);
            const active = document.activeElement;
            if (current.contains(active) && active.id) focus = active.id;
            for (const section of current.querySelectorAll('details[id]')) {
                const next = replacement.querySelector('#' + section.id);
                if (next) next.open = section.open;
            }
            const scroll = drawer.scrollTop;
            current.replaceWith(replacement);
            draftCategory = null;
            initializeControls();
            if (draft) {
                drawer.scrollTop = scroll;
            } else {
                syncLocation(url, push);
            }
            const target = focus && document.getElementById(focus);
            if (top) {
                find('h1').focus({ preventScroll: true });
                root.scrollIntoView({ block: 'start' });
            } else if (target && root.contains(target) && target.getClientRects().length) {
                target.focus({ preventScroll: true });
            } else if (focus) {
                find(draft ? '#catalogApply' : 'h1').focus({ preventScroll: true });
            }
        } catch (error) {
            if (request !== pending) return;
            if (draft) {
                readPrices();
                apply.textContent = apply.dataset.apply;
            } else location.assign(url.href);
        } finally {
            if (request === pending) {
                pending = null;
                root.removeAttribute('aria-busy');
            }
        }
    }

    function update({ category, focus, top, submit = false } = {}) {
        const form = find('#catalogFilters');
        const range = readPrices();
        if (!range) return;
        delete form.dataset.priceEdited;
        if (category) draftCategory = category;
        const url = filterUrl(form.action, new FormData(form), range, draftCategory);
        if (submit && drawer.open) {
            closeFilters();
            top = true;
        }
        refresh(url, { focus, top });
    }

    function slide(input) {
        const minimum = find('#minPrice');
        const maximum = find('#maxPrice');
        const low = find('#catalogLow');
        const high = find('#catalogHigh');
        if (input === low) {
            const value = Math.min(Math.round(low.valueAsNumber), high.valueAsNumber);
            minimum.value = value > 0 ? value : '';
        } else {
            const value = Math.max(Math.round(high.valueAsNumber), low.valueAsNumber);
            maximum.value = value < Number(high.max) ? value : '';
        }
        readPrices();
    }

    root.addEventListener('input', event => {
        const el = event.target;
        if (el.type !== 'range' && el.type !== 'text') return;
        cancelRequest();
        if (drawer.open) apply.textContent = apply.dataset.apply;
        if (el.type === 'range') slide(el);
        else {
            el.form.dataset.priceEdited = 'true';
            readPrices();
        }
    });
    // Commit the pair even when the second price field was only tabbed through.
    root.addEventListener('focusout', event => {
        const el = event.target;
        if (el.type !== 'text' || !el.form?.dataset.priceEdited) return;
        setTimeout(() => {
            if (el.isConnected && el.form?.dataset.priceEdited &&
                !document.activeElement?.closest('.catalog-fields') && !pending) update();
        }, 0);
    });
    root.addEventListener('change', event => {
        const el = event.target;
        if (el.form?.id !== 'catalogFilters' || el.type === 'text') return;
        update({ focus: el.id, top: el.id === 'catalogSize' });
    });
    root.addEventListener('keydown', event => {
        const el = event.target;
        if (el.type === 'text' && event.key === 'Enter') {
            event.preventDefault();
            update({ focus: el.id });
        }
        if (el.type !== 'range') return;
        const step = { ArrowLeft: -1, ArrowDown: -1, ArrowRight: 1, ArrowUp: 1 }[event.key];
        if (!step) return;
        event.preventDefault();
        el.value = el.valueAsNumber + step;
        slide(el);
        update({ focus: el.id });
    });
    root.addEventListener('submit', event => {
        if (event.target.id !== 'catalogFilters') return;
        event.preventDefault();
        update({ submit: true });
    });
    root.addEventListener('click', event => {
        if (event.defaultPrevented || event.button || event.ctrlKey || event.metaKey || event.shiftKey || event.altKey) return;
        const el = event.target;
        if (el.closest('#catalogOpen')) return openFilters();
        if (el.closest('[data-close]') || el === drawer || el === preview) {
            if (el instanceof HTMLDialogElement) {
                const box = el.getBoundingClientRect();
                if (event.clientX >= box.left && event.clientX <= box.right &&
                    event.clientY >= box.top && event.clientY <= box.bottom) return;
            }
            if (drawer.open) closeFilters();
            else preview.close();
            return;
        }

        const card = el.closest('[data-catalog-card]');
        if (card) {
            event.preventDefault();
            quickView(card);
            return;
        }
        const link = el.closest('a[data-catalog-link][href], #catalogDrawerReset');
        if (!link || link.origin !== location.origin) return;
        event.preventDefault();
        if (link === reset) {
            draftCategory = null;
            apply.disabled = true;
            refresh(new URL(link.href), { focus: reset.id });
        } else if (link.closest('#catalogFilters')) {
            update({ category: link.href, focus: link.id });
        } else {
            draftCategory = null;
            refresh(new URL(link.href), { focus: link.id || 'catalogTitle', top: !!link.closest('.catalog-pagination, .catalog-empty') });
        }
    });

    root.addEventListener('error', event => {
        if (event.target.tagName === 'IMG') event.target.hidden = true;
    }, true);
    drawer.addEventListener('cancel', event => {
        event.preventDefault();
        closeFilters();
    });
    mobile.addEventListener('change', () => { if (!mobile.matches) closeFilters(); });
    window.addEventListener('popstate', () => {
        closeFilters();
        preview.close();
        draftCategory = null;
        refresh(new URL(location.href), { push: false });
    });
    initializeControls();
    root.classList.add('is-enhanced');
})();
