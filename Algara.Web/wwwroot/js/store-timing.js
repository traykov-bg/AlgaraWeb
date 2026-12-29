(function () {
    'use strict';

    // Both the initial preview and each recalculated quote carry localized public copy only.
    // A comparison does not change the order, submit a split or alter the payment plan.
    function mount(page, checkout) {
        let selected, split = false, root, options, canRequest;

        function show() {
            if (!root) return;
            const picker = root.querySelector('[data-timing-mode]');
            const method = checkout ? page.querySelector('[name="DeliveryChoice"]:checked')?.value : selected;
            const timing = options.find(o => o.mode === method) || (checkout ? null : options[0]);
            root.hidden = !timing;
            if (checkout) {
                // Eligibility depends on the latest quantities, even while previewing another method.
                const request = root.querySelector('#RequestSplit');
                const available = !!timing && canRequest;
                root.querySelector('[data-timing-request]').hidden = !available;
                request.disabled = !available;
                if (!available) request.checked = false;
            }
            if (!timing) return;
            selected = timing.mode;
            if (picker) {
                picker.value = selected;
                picker.parentElement.hidden = false;
            }
            const compare = canRequest && !!timing.splitLabel;
            if (!compare) split = false;
            root.querySelector('[data-timing-switch]').hidden = !compare;
            root.querySelector('[data-timing-common]').hidden = split;
            root.querySelector('[data-timing-parcels]').hidden = !split;
            for (const button of root.querySelectorAll('[data-timing-split]')) {
                button.setAttribute('aria-pressed', String((button.dataset.timingSplit === 'yes') === split));
            }
            for (const label of root.querySelectorAll('[data-timing-text]')) {
                const text = timing[label.dataset.timingText] || '';
                label.hidden = !text;
                if (label.textContent !== text) label.textContent = text;
            }
        }

        function read() {
            root = page.querySelector('[data-store-timing]');
            if (!root) return;
            options = JSON.parse(root.dataset.storeTiming);
            canRequest = options[0]?.canRequestSplit === true;
            show();
        }

        if (checkout) {
            page.addEventListener('checkout:timing', event => {
                if (!root) return;
                options = [event.detail, ...options.filter(o => o.mode !== event.detail.mode)];
                canRequest = event.detail.canRequestSplit === true;
                show();
            });
        } else page.addEventListener('cart:refreshed', read);

        page.addEventListener('change', event => {
            if (event.target.matches('[data-timing-mode]')) selected = event.target.value;
            else if (!checkout || event.target.id !== 'delivery-method') return;
            show();
        });
        page.addEventListener('click', event => {
            const button = event.target.closest('[data-timing-split]');
            if (!button) return;
            split = button.dataset.timingSplit === 'yes';
            show();
        });
        read();
    }

    if (typeof module !== 'undefined') module.exports = { mount };
    if (typeof document !== 'undefined') {
        const cart = document.querySelector('[data-cart-page]');
        const form = document.getElementById('delivery-quote-form');
        if (cart) mount(cart, false);
        if (form) mount(form, true);
    }
})();
