(function () {
    'use strict';

    function swipe(surface, move) {
        let start;
        surface.addEventListener('touchstart', event => {
            start = event.touches.length === 1 ? event.touches[0] : null;
        }, { passive: true });
        surface.addEventListener('touchend', event => {
            if (!start) return;
            const dx = start.clientX - event.changedTouches[0].clientX;
            const dy = start.clientY - event.changedTouches[0].clientY;
            start = null;
            if (Math.abs(dx) <= 40 || Math.abs(dx) <= Math.abs(dy) * 1.5) return;
            if (event.cancelable) event.preventDefault();
            move(Math.sign(dx));
        }, { passive: false });
    }

    function initializeGallery(gallery) {
        const detail = gallery.closest('[data-product-detail]');
        const find = selector => gallery.querySelector(selector);
        const items = Array.from(gallery.querySelectorAll('[data-gallery-kind]'));
        if (!items.length || !detail) return;
        const swatch = items.find(item => item.dataset.galleryKind === 'swatch');
        const dimensions = items.find(item => item.dataset.galleryKind === 'dimensions');
        const thumbs = find('.album-thumbs');
        const frame = find('.album-open .album-media');
        const open = find('[data-gallery-open]');
        const viewer = find('[data-gallery-dialog]');
        const zoom = viewer.querySelector('.album-media');
        const supportsModal = typeof viewer.showModal === 'function';
        const failed = new Set();
        let current = items.find(item => item.getAttribute('aria-pressed') === 'true') || items[0];
        let enlarged;
        let choice;

        const visible = () => items.filter(item => !item.hidden);
        const imageOf = item => item.dataset.gallerySrc || item.dataset.swatchImage;
        const blank = item => item !== dimensions && !item.dataset.swatchHex &&
            (!imageOf(item) || failed.has(imageOf(item)));

        function caption(item) {
            if (blank(item)) return gallery.dataset.noPhotoNote;
            if (item === dimensions) return item.getAttribute('aria-label');
            if (item === swatch) return choice.name;
            if (!choice) return '';
            return choice.exactImage === 'true' && choice.image === imageOf(item)
                ? gallery.dataset.exactPhotoNote : gallery.dataset.basePhotoNote;
        }

        function setImage(image, url) {
            image.hidden = !url || failed.has(url);
            if (!url) image.removeAttribute('src');
            else if (!image.hidden && image.getAttribute('src') !== url) image.src = url;
        }

        function paint(surface, item) {
            surface.dataset.kind = item.dataset.galleryKind;
            surface.style.backgroundColor = item.dataset.swatchHex || '';
            surface.querySelector('svg')?.remove();
            if (item === dimensions) surface.append(dimensions.querySelector('svg').cloneNode(true));
            const image = surface.querySelector('img');
            image.alt = item === swatch ? choice.name : gallery.dataset.productName;
            setImage(image, imageOf(item));
            surface.querySelector('.album-blank').hidden = !blank(item);
        }

        // Keep furniture in frame when a square or portrait photo meets a wide gallery.
        const photo = frame.querySelector('img');
        function fitPhoto() {
            const ratio = (photo.naturalWidth * frame.clientHeight) / (photo.naturalHeight * frame.clientWidth);
            frame.classList.toggle('fill-frame', ratio >= 0.94 && ratio <= 1.33);
        }
        photo.addEventListener('load', fitPhoto);
        if (typeof ResizeObserver !== 'undefined') new ResizeObserver(fitPhoto).observe(frame);

        function select(item) {
            current = item;
            paint(frame, item);
            if (photo.complete) fitPhoto();
            open.disabled = !supportsModal || blank(item);
            find('.album-lens').hidden = open.disabled;
            const discount = find('.album-discount');
            if (discount) discount.hidden = item === swatch || item === dimensions;
            const note = caption(item);
            find('.album-caption').hidden = blank(item) || !note;
            find('[data-variant-photo-note]').textContent = note;
            const slides = visible();
            thumbs.hidden = find('.album-controls').hidden = slides.length < 2;
            const number = n => String(n).padStart(2, '0');
            find('.album-count').textContent = number(slides.indexOf(item) + 1) + ' / ' + number(slides.length);
            for (const thumb of items) {
                thumb.setAttribute('aria-pressed', String(thumb === item));
                thumb.classList.toggle('is-selected', thumb === item);
            }
            // Scroll the strip, never the page, on a variant change.
            const left = item.offsetLeft - 5;
            const right = left + item.offsetWidth + 10;
            if (left < thumbs.scrollLeft) thumbs.scrollLeft = left;
            else if (right > thumbs.scrollLeft + thumbs.clientWidth) thumbs.scrollLeft = right - thumbs.clientWidth;
        }

        function enlarge(item) {
            if (!supportsModal || !item || item.hidden) return;
            enlarged = item;
            paint(zoom, item);
            viewer.dataset.kind = item.dataset.galleryKind;
            viewer.querySelector('h2').textContent = item === swatch ? choice.name :
                item === dimensions ? caption(item) : gallery.dataset.productName;
            const label = item.getAttribute('aria-label');
            const note = caption(item);
            viewer.querySelector('.album-nav span').textContent = note && note !== label ? label + ' · ' + note : label;
            for (const button of viewer.querySelectorAll('[data-gallery-step]')) button.hidden = visible().length < 2;
            if (!viewer.open) viewer.showModal();
        }

        function move(step, focusThumb = false) {
            const slides = visible();
            const start = slides.indexOf(viewer.open ? enlarged : current);
            const index = step === 'Home' ? 0 : step === 'End' ? slides.length - 1 :
                (start + step + slides.length) % slides.length;
            if (viewer.open) enlarge(slides[index]);
            else {
                select(slides[index]);
                if (focusThumb) current.focus({ preventScroll: true });
            }
        }

        for (const item of items) item.addEventListener('click', () => select(item));
        for (const button of gallery.querySelectorAll('[data-gallery-step]')) {
            button.addEventListener('click', () => move(Number(button.dataset.galleryStep)));
        }
        open.addEventListener('click', () => enlarge(current));
        find('[data-gallery-close]').addEventListener('click', () => viewer.close());
        zoom.addEventListener('click', () => viewer.close());
        viewer.addEventListener('click', event => {
            if (event.target !== viewer) return;
            const rect = viewer.getBoundingClientRect();
            if (event.clientX < rect.left || event.clientX > rect.right ||
                event.clientY < rect.top || event.clientY > rect.bottom) viewer.close();
        });
        gallery.addEventListener('keydown', event => {
            if (event.altKey || event.ctrlKey || event.metaKey || event.shiftKey) return;
            const step = { ArrowLeft: -1, ArrowRight: 1, Home: 'Home', End: 'End' }[event.key];
            if (!step) return;
            event.preventDefault();
            move(step, thumbs.contains(event.target));
        });
        swipe(frame, move);
        swipe(zoom, move);

        detail.addEventListener('product:variant', event => {
            choice = event.detail.dataset;
            if (swatch) {
                swatch.hidden = !choice.swatchImage && !choice.swatchHex;
                swatch.dataset.swatchImage = choice.swatchImage || '';
                swatch.dataset.swatchHex = choice.swatchHex || '';
                swatch.style.backgroundColor = swatch.dataset.swatchHex;
                swatch.classList.toggle('is-missing', blank(swatch));
                setImage(swatch.querySelector('img'), choice.swatchImage);
            }
            select(items.find(item => choice.image && item.dataset.gallerySrc === choice.image) || items[0]);
        });
        detail.addEventListener('product:swatch', () => enlarge(swatch));
        detail.addEventListener('product:dimensions', () => enlarge(dimensions));

        function unavailable(image) {
            const url = image.getAttribute('src');
            if (!url || failed.has(url)) return;
            failed.add(url);
            for (const item of items.filter(item => imageOf(item) === url)) {
                item.querySelector('img').hidden = true;
                item.classList.toggle('is-missing', blank(item));
            }
            if (url === imageOf(current)) select(current);
            if (viewer.open && url === imageOf(enlarged)) enlarge(enlarged);
        }
        gallery.addEventListener('error', event => {
            if (event.target.tagName === 'IMG') unavailable(event.target);
        }, true);
        select(current);
        for (const image of gallery.querySelectorAll('img[src]')) {
            if (image.complete && !image.naturalWidth) unavailable(image);
        }
    }

    if (typeof module !== 'undefined') module.exports = { initializeGallery };
    if (typeof document !== 'undefined') {
        document.querySelectorAll('[data-product-gallery]').forEach(initializeGallery);
    }
})();
