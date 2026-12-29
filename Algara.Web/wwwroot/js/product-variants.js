(function () {
    'use strict';

    function initializePicker(picker, detail, document, browser) {
        const choices = Array.from(picker.querySelectorAll('[data-variant-id]'));
        if (!choices.length) return;
        const fabric = picker.querySelector('[data-variant-fabric]');
        const filters = picker.querySelector('[data-variant-filters]');
        const compare = picker.querySelector('[data-fabric-compare]');
        const dialog = picker.querySelector('[data-fabric-dialog]');
        const fabricButtons = picker.querySelectorAll('[data-select-fabric]');
        const zoom = picker.querySelector('[data-swatch-zoom]');
        const grid = picker.querySelector('[data-variant-grid]');
        const canZoom = typeof browser?.HTMLDialogElement?.prototype.showModal === 'function';
        let selected;

        function text(selector, value) {
            const element = detail.querySelector(selector);
            if (element) element.textContent = value || '';
        }

        function announce(type) {
            if (browser?.CustomEvent) detail.dispatchEvent(new browser.CustomEvent(type, { detail: selected }));
        }

        function updateAddress(choice) {
            if (!browser?.history || !browser.location) return;
            const url = new URL(browser.location.href);
            url.searchParams.set('variant', choice.getAttribute('data-variant-id'));
            browser.history.replaceState(browser.history.state, '', url.pathname + url.search + url.hash);
            document.querySelectorAll('.algara-language-selector input[name="returnUrl"], #loginModal input[name="returnUrl"]').forEach(input => {
                input.value = url.pathname + url.search;
            });
        }

        // Deep-linked colours and the first colour of a new fabric can lie outside a long grid.
        // Move only the swatches and leave the product gallery in place.
        function reveal(choice) {
            if (!grid || grid.scrollHeight <= grid.clientHeight) return;
            const bounds = grid.getBoundingClientRect();
            const chip = choice.getBoundingClientRect();
            const gap = 10;
            if (chip.top < bounds.top + gap) grid.scrollTop += chip.top - bounds.top - gap;
            else if (chip.bottom > bounds.bottom - gap) grid.scrollTop += chip.bottom - bounds.bottom + gap;
        }

        function select(choice, updateUrl) {
            selected = choice;
            choices.forEach(candidate => {
                const active = candidate === choice;
                candidate.classList.toggle('is-selected', active);
                candidate.setAttribute('aria-pressed', String(active));
            });
            text('[data-selected-color]', choice.getAttribute('data-color'));
            text('[data-variant-price]', choice.getAttribute('data-price'));
            text('[data-variant-original]', choice.getAttribute('data-original'));
            text('[data-variant-name]', choice.getAttribute('data-name'));
            text('[data-variant-status]', choice.getAttribute('data-status'));
            detail.querySelector('[data-variant-status]')?.setAttribute('data-availability', choice.getAttribute('data-availability'));

            const cartVariant = detail.querySelector('[data-cart-variant]');
            if (cartVariant) cartVariant.value = choice.getAttribute('data-variant-id');
            const action = detail.querySelector('[data-product-action]');
            const submit = detail.querySelector('[data-product-submit]');
            if (action && submit) {
                const unavailable = choice.getAttribute('data-availability') === 'OutOfStock';
                action.hidden = unavailable;
                submit.disabled = unavailable;
                const quantity = detail.querySelector('.detail-quantity input');
                if (quantity) quantity.disabled = unavailable;
                const inquiry = choice.getAttribute('data-inquiry') === 'true';
                if (unavailable) {
                    action.removeAttribute('action');
                    submit.removeAttribute('formaction');
                } else {
                    const target = action.getAttribute(inquiry ? 'data-inquiry-action' : 'data-cart-action');
                    action.setAttribute('action', target);
                    submit.setAttribute('formaction', target);
                }
                text('[data-product-action-label]', action.getAttribute(inquiry ? 'data-inquiry-label' : 'data-cart-label'));
                detail.querySelector('[data-product-action-icon]')?.classList.toggle('is-inquiry', inquiry);
            }

            if (zoom) zoom.hidden = !canZoom || !(choice.getAttribute('data-swatch-image') || choice.getAttribute('data-swatch-hex'));
            reveal(choice);
            // Gallery, price breakdown and delivery all follow the same server-rendered choice.
            announce('product:variant');
            if (updateUrl) updateAddress(choice);
        }

        function showFabricColors() {
            choices.forEach(choice => {
                choice.closest('[data-variant-option]').hidden = !!fabric && choice.getAttribute('data-fabric') !== fabric.value;
            });
            fabricButtons.forEach(button => {
                button.setAttribute('aria-pressed', String(button.getAttribute('data-select-fabric') === fabric.value));
            });
        }

        function visibleChoices() {
            return choices.filter(choice => !choice.closest('[data-variant-option]').hidden);
        }

        function changeFabric() {
            showFabricColors();
            const first = visibleChoices()[0];
            if (first) select(first, true);
        }

        choices.forEach(choice => {
            choice.addEventListener('click', event => {
                if (event.ctrlKey || event.metaKey || event.shiftKey || event.altKey || event.button > 0) return;
                event.preventDefault();
                select(choice, true);
            });
            choice.addEventListener('keydown', event => {
                if (event.ctrlKey || event.metaKey || event.altKey) return;
                if (event.key === ' ') {
                    event.preventDefault();
                    select(choice, true);
                    return;
                }
                const forward = event.key === 'ArrowRight' || event.key === 'ArrowDown';
                const backward = event.key === 'ArrowLeft' || event.key === 'ArrowUp';
                if (!forward && !backward && event.key !== 'Home' && event.key !== 'End') return;
                event.preventDefault();
                const visible = visibleChoices();
                const index = visible.indexOf(choice);
                const target = event.key === 'Home' ? visible[0] : event.key === 'End' ? visible[visible.length - 1] :
                    visible[(index + (forward ? 1 : -1) + visible.length) % visible.length];
                if (target) { target.focus(); select(target, true); }
            });
        });

        if (fabric) fabric.addEventListener('change', changeFabric);
        if (fabric && compare && typeof dialog?.showModal === 'function') {
            compare.hidden = false;
            compare.addEventListener('click', () => {
                dialog.showModal();
                dialog.scrollTop = 0;
            });
            dialog.querySelector('[data-fabric-close]').addEventListener('click', () => dialog.close());
            dialog.addEventListener('click', event => {
                if (event.target !== dialog) return;
                const box = dialog.getBoundingClientRect();
                if (event.clientX < box.left || event.clientX > box.right ||
                    event.clientY < box.top || event.clientY > box.bottom) dialog.close();
            });
            fabricButtons.forEach(button => button.addEventListener('click', () => {
                const value = button.getAttribute('data-select-fabric');
                dialog.close();
                if (fabric.value !== value) {
                    fabric.value = value;
                    changeFabric();
                }
                fabric.focus({ preventScroll: true });
            }));
        }
        zoom?.addEventListener('click', () => announce('product:swatch'));
        picker.addEventListener('error', event => {
            if (event.target.tagName === 'IMG') event.target.hidden = true;
        }, true);
        picker.querySelectorAll('img').forEach(image => {
            if (image.complete && !image.naturalWidth) image.hidden = true;
        });

        const initial = choices.find(choice => choice.getAttribute('data-variant-id') === picker.getAttribute('data-initial-variant')) || choices[0];
        if (fabric) fabric.value = initial.getAttribute('data-fabric');
        showFabricColors();
        if (filters) filters.hidden = false;
        picker.classList.toggle('is-enhanced', true);
        select(initial, false);
    }

    if (typeof module !== 'undefined' && module.exports) module.exports = { initializePicker };
    if (typeof document !== 'undefined') {
        document.querySelectorAll('[data-variant-picker]').forEach(picker => {
            const detail = picker.closest('[data-product-detail]');
            if (detail) initializePicker(picker, detail, document, window);
        });
    }
})();
