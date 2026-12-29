(function () {
    'use strict';

    function quantityControls(group) {
        const input = group.querySelector('input');
        const steps = group.querySelectorAll('button[data-step]');
        function update() {
            for (const step of steps) {
                step.disabled = Number(step.dataset.step) < 0
                    ? input.valueAsNumber <= Number(input.min)
                    : input.valueAsNumber >= Number(input.max);
            }
        }
        for (const step of steps) {
            step.hidden = false;
            step.addEventListener('click', () => {
                if (Number(step.dataset.step) < 0) input.stepDown();
                else input.stepUp();
                update();
            });
        }
        input.addEventListener('input', update);
        group.classList.add('is-ready');
        update();
    }

    function information(root, hash = location.hash) {
        const list = root.querySelector('.detail-tabs');
        const tabs = Array.from(list.querySelectorAll('[role=tab]'));
        const panels = tabs.map(tab => root.querySelector('#' + tab.getAttribute('aria-controls')));
        const delivery = root.querySelector('[data-delivery-link]');

        function select(index, focus) {
            tabs.forEach((tab, i) => {
                tab.setAttribute('aria-selected', String(index === i));
                tab.tabIndex = index === i ? 0 : -1;
                panels[i].hidden = index !== i;
            });
            if (focus) tabs[index].focus({ preventScroll: true });
        }
        list.setAttribute('role', 'tablist');
        tabs.forEach((tab, i) => {
            const panel = panels[i];
            panel.setAttribute('role', 'tabpanel');
            panel.setAttribute('aria-labelledby', tab.id);
            panel.tabIndex = 0;
            tab.addEventListener('click', () => select(i, false));
            tab.addEventListener('keydown', event => {
                const keys = { Home: 0, End: tabs.length - 1, ArrowLeft: i - 1, ArrowRight: i + 1 };
                if (!Object.hasOwn(keys, event.key)) return;
                event.preventDefault();
                select((keys[event.key] + tabs.length) % tabs.length, true);
            });
        });
        list.hidden = false;
        select(Math.max(0, panels.findIndex(panel => '#' + panel.id === hash)), false);
        delivery?.addEventListener('click', event => {
            if (event.ctrlKey || event.shiftKey || event.metaKey || event.altKey) return;
            event.preventDefault();
            select(panels.findIndex(panel => panel.id === 'detail-delivery'), true);
            list.scrollIntoView({ block: 'center' });
        });
    }

    function initialize(root) {
        const find = selector => root.querySelector(selector);
        const priceInfo = find('[data-price-info]');
        const priceDialog = find('#unitPriceDialog');
        const delivery = find('[data-delivery-link]');
        const quantity = find('.detail-quantity');
        const swatch = find('[data-show-swatch]');
        const diagram = find('[data-show-dimensions]');
        if (quantity) quantityControls(quantity);
        information(root);

        if (priceDialog && typeof priceDialog.showModal === 'function') {
            priceInfo.hidden = false;
            priceInfo.addEventListener('click', () => priceDialog.showModal());
            find('[data-price-close]').addEventListener('click', () => priceDialog.close());
            priceDialog.addEventListener('click', event => {
                if (event.target !== priceDialog) return;
                const box = priceDialog.getBoundingClientRect();
                if (event.clientX < box.left || event.clientX > box.right ||
                    event.clientY < box.top || event.clientY > box.bottom) priceDialog.close();
            });
        }
        const canEnlarge = typeof find('[data-gallery-dialog]')?.showModal === 'function';
        if (diagram && canEnlarge) {
            diagram.disabled = false;
            diagram.addEventListener('click', () => root.dispatchEvent(new CustomEvent('product:dimensions')));
        }
        if (swatch && canEnlarge) {
            swatch.addEventListener('click', () => root.dispatchEvent(new CustomEvent('product:swatch')));
            swatch.querySelector('img').addEventListener('error', event => {
                event.target.hidden = true;
                if (!swatch.style.backgroundColor) swatch.hidden = true;
            });
        }

        // The server formats the exact amounts and lead times. No client-side repricing.
        root.addEventListener('product:variant', event => {
            const choice = event.detail.dataset;
            find('[data-price-extra]').textContent = choice.surcharge;
            find('[data-price-total]').textContent = choice.price;
            const lead = delivery.dataset[choice.availability.toLowerCase()];
            root.querySelectorAll('[data-lead]').forEach(label => label.textContent = lead);
            find('[data-delivery-confirmation]').hidden = choice.availability === 'OutOfStock';
            if (!swatch || !canEnlarge) return;
            const image = swatch.querySelector('img');
            swatch.hidden = !(choice.swatchImage || choice.swatchHex);
            swatch.style.backgroundColor = choice.swatchHex;
            swatch.querySelector('span').textContent = choice.name;
            image.hidden = !choice.swatchImage;
            if (choice.swatchImage) image.src = choice.swatchImage;
            else image.removeAttribute('src');
        });
    }

    if (typeof module !== 'undefined') module.exports = { quantityControls, information };
    if (typeof document !== 'undefined') document.querySelectorAll('[data-product-detail]').forEach(initialize);
})();
