(function () {
    'use strict';

    function initializeHero(slides, bar) {
        if (!bar || slides.children.length < 2) return;
        const [back, next, toggle] = bar.querySelectorAll('button');
        const meter = bar.querySelector('progress');
        const number = bar.querySelector('b');
        const count = slides.children.length;
        const motion = matchMedia('(prefers-reduced-motion: reduce)');
        const page = slides.ownerDocument;
        let current = 0;
        let timer;
        let automatic = !motion.matches;
        let pointingAtLink = false;

        function schedule() {
            clearTimeout(timer);
            if (automatic && !page.hidden && !pointingAtLink && !slides.contains(page.activeElement)) {
                timer = setTimeout(() => move(1), 5000);
            }
        }

        function prepareNextImage() {
            const image = slides.children[(current + 1) % count].querySelector('img');
            if (image) image.loading = 'eager';
        }

        function move(step) {
            slides.children[current].inert = true;
            current = (current + step + count) % count;
            slides.children[current].inert = false;
            meter.value = current + 1;
            number.textContent = String(current + 1).padStart(2, '0');
            prepareNextImage();
            schedule();
        }

        function setPlayback(enabled) {
            automatic = enabled;
            toggle.classList.toggle('paused', !enabled);
            toggle.title = enabled ? toggle.dataset.pause : toggle.dataset.play;
            toggle.setAttribute('aria-label', toggle.title);
            slides.setAttribute('aria-live', enabled ? 'off' : 'polite');
            schedule();
        }

        back.addEventListener('click', () => move(-1));
        next.addEventListener('click', () => move(1));
        toggle.addEventListener('click', () => setPlayback(!automatic));
        page.addEventListener('visibilitychange', schedule);
        motion.addEventListener('change', event => { if (event.matches) setPlayback(false); });
        // Keep the destination still while the visitor is choosing a link.
        slides.addEventListener('focusin', schedule);
        slides.addEventListener('focusout', schedule);
        for (const link of slides.querySelectorAll('a')) {
            link.addEventListener('pointerenter', event => {
                if (event.pointerType === 'touch') return;
                pointingAtLink = true;
                schedule();
            });
            link.addEventListener('pointerleave', () => {
                pointingAtLink = false;
                schedule();
            });
        }
        prepareNextImage();
        setPlayback(automatic);
        bar.hidden = false;
    }

    function columns(grid) {
        return Number(getComputedStyle(grid).getPropertyValue('--columns')) || 1;
    }

    function initializeOffers(rail, controls) {
        if (!rail || !rail.children.length) return;
        const cards = Array.from(rail.children);
        const [back, next] = controls.querySelectorAll('button');
        let pageSize = 0;

        function syncButtons() {
            const end = rail.scrollWidth - rail.clientWidth;
            controls.hidden = end <= 1;
            back.disabled = rail.scrollLeft <= 1;
            next.disabled = rail.scrollLeft >= end - 1;
        }

        function layout() {
            const size = columns(rail);
            if (size !== pageSize) {
                pageSize = size;
                const empty = (size - cards.length % size) % size;
                rail.classList.toggle('partial', empty !== 0);
                rail.style.setProperty('--empty', empty);
                cards.forEach((card, i) => card.classList.toggle('page-start', i % size === 0));
            }
            syncButtons();
        }

        function move(direction, focused = -1) {
            if (cards.length <= pageSize) return;
            const start = cards[0].offsetLeft;
            const stride = cards[pageSize].offsetLeft - start;
            const page = focused < 0 ? Math.round(rail.scrollLeft / stride) : Math.floor(focused / pageSize);
            const target = (page + direction) * pageSize;
            if (target < 0 || target >= cards.length) return;
            if (focused >= 0) {
                const index = Math.min(target + focused % pageSize, cards.length - 1);
                cards[index].focus({ preventScroll: true });
            }
            rail.scrollTo({
                left: cards[target].offsetLeft - start,
                behavior: matchMedia('(prefers-reduced-motion: reduce)').matches ? 'instant' : 'smooth'
            });
        }

        back.addEventListener('click', () => move(-1));
        next.addEventListener('click', () => move(1));
        rail.addEventListener('scroll', syncButtons, { passive: true });
        rail.addEventListener('keydown', event => {
            if (event.altKey || event.ctrlKey || event.metaKey ||
                !['ArrowLeft', 'ArrowRight', 'Home', 'End'].includes(event.key)) return;
            event.preventDefault();
            if (event.key === 'Home' || event.key === 'End') {
                cards[event.key === 'Home' ? 0 : cards.length - 1].focus();
                return;
            }
            move(event.key === 'ArrowRight' ? 1 : -1, cards.indexOf(event.target));
        });
        rail.classList.add('is-paged');
        layout();
        if (typeof ResizeObserver === 'function') new ResizeObserver(layout).observe(rail);
        else window.addEventListener('resize', layout);
    }

    function initializeCategories(grid, more, count, initial = 4) {
        if (!grid || !more) return;
        const cards = Array.from(grid.children);
        let shown = 0;
        function reveal(limit) {
            const end = Math.min(limit, cards.length);
            for (let i = shown; i < end; i++) cards[i].hidden = false;
            shown = end;
            count.textContent = count.dataset.format.replace('{0}', shown).replace('{1}', cards.length);
            more.hidden = shown === cards.length;
        }
        // Without JavaScript the links remain accessible in the initial HTML.
        const start = Number.isSafeInteger(initial) && initial > 4 ? initial : 4;
        cards.slice(start).forEach(card => { card.hidden = true; });
        reveal(start);
        more.addEventListener('click', event => {
            const first = cards[shown];
            reveal(shown + 2 * columns(grid));
            if (first && (event.detail === 0 || more.hidden)) first.focus({ preventScroll: true });
        });
        return () => shown;
    }

    if (typeof module !== 'undefined') module.exports = { initializeHero, initializeOffers, initializeCategories };
    if (typeof document === 'undefined') return;

    const home = document.querySelector('.store-home');
    if (!home) return;
    function hideBrokenImage(event) {
        if (event.target.tagName === 'IMG') event.target.hidden = true;
    }
    home.addEventListener('error', hideBrokenImage, true);
    for (const image of home.querySelectorAll('img')) {
        if (image.complete && !image.naturalWidth) image.hidden = true;
    }
    // Keep wide banners legible in a shallow frame. Only the side margins use the backdrop.
    for (const image of home.querySelectorAll('.home-scene img')) {
        function fitBanner() {
            if (image.naturalWidth < 1.5 * image.naturalHeight || !image.naturalWidth) return;
            const scene = image.parentElement;
            scene.style.setProperty('--banner-image', 'url("' + CSS.escape(image.src) + '")');
            scene.classList.add('landscape');
        }
        if (image.complete) fitBanner();
        else image.addEventListener('load', fitBanner, { once: true });
    }
    initializeHero(home.querySelector('#homeSlides'), home.querySelector('.home-slide-bar'));
    initializeOffers(home.querySelector('#offers'), home.querySelector('#offerControls'));
    const expanded = Number(new URLSearchParams(location.search).get('categories'));
    const shown = initializeCategories(home.querySelector('#categoryGrid'), home.querySelector('.home-more'),
        home.querySelector('.home-count'), expanded);
    if (shown) {
        for (const form of document.querySelectorAll('form.algara-language-selector')) {
            form.addEventListener('submit', () => {
                if (shown() <= 4) return;
                const target = form.elements.returnUrl;
                const url = new URL(target.value, location.origin);
                url.searchParams.set('categories', shown());
                target.value = url.pathname + url.search;
            });
        }
    }
})();
