(function () {
    'use strict';

    // Serialize writes, keeping only the latest unsent quantity per product and variant.
    // In particular a guest's next POST must use the cookie from the preceding response.
    function edits(save) {
        const pending = new Map();
        let running;
        async function drain() {
            let accepted = true;
            while (pending.size) {
                const [key, value] = pending.entries().next().value;
                pending.delete(key);
                if (!await save(key, value)) accepted = false;
            }
            return accepted;
        }
        return {
            pending,
            flush() {
                if (!running) running = drain().finally(() => { running = null; });
                return running;
            },
            busy: () => !!running || pending.size > 0
        };
    }

    function undoFor(rows, key) {
        const removed = key ? rows.filter(item => item.cartLine === key) : rows;
        if (!removed.length || removed.some(item => item.issue !== 'None')) return null;
        return { rows: removed, position: rows.indexOf(removed[0]) };
    }

    // Stock notices describe the last quantity confirmed by the server, never a draft.
    function syncAvailability(row, input) {
        const current = input.validity.valid && input.valueAsNumber === Number(row.dataset.quantity);
        row.classList.toggle('is-editing', !current);
        const notice = row.querySelector('[data-cart-manufacture]');
        if (!notice) return;
        if (current) input.setAttribute('aria-describedby', notice.id);
        else input.removeAttribute('aria-describedby');
    }

    function mount(page) {
        let cart = page.querySelector('[data-store-cart]');
        const status = page.querySelector('[data-cart-status]');
        const error = page.querySelector('[data-cart-failed]');
        const confirmClear = page.querySelector('[data-clear-dialog]');
        const queue = edits(saveQuantity);
        let timer, undo, locked = false;
        const line = (key, root = cart) => root.querySelector('[data-cart-line="' + key + '"]');
        const field = row => row.querySelector('input[name=quantity]');
        const formFor = (action, key) => (key ? line(key) : cart)?.querySelector('[data-cart-form="' + action + '"]');

        function dock() {
            const slot = cart.querySelector('[data-cart-proceed]');
            if (slot) slot.classList.toggle('is-docked', slot.getBoundingClientRect().bottom > window.innerHeight - 8);
        }

        function updateButtons(input) {
            for (const step of input.parentElement.querySelectorAll('[data-cart-step]')) {
                step.disabled = step.dataset.cartStep === '-1'
                    ? input.valueAsNumber <= Number(input.min) : input.valueAsNumber >= Number(input.max);
            }
        }

        function failure() {
            // The server might have committed even if the redirect failed. Never replay a mutation.
            queue.pending.clear();
            error.hidden = false;
            cart.inert = true;
            error.querySelector('a').focus();
            return false;
        }

        async function post(form) {
            const response = await fetch(form.action, {
                method: 'POST', mode: 'same-origin', credentials: 'same-origin',
                body: new FormData(form), headers: { 'X-Requested-With': 'XMLHttpRequest' }
            });
            if (!response.ok || !response.redirected) throw new Error('Cart change failed');
            const template = document.createElement('template');
            template.innerHTML = await response.text();
            const snapshot = template.content.querySelector('[data-store-cart]');
            if (!snapshot) throw new Error('Cart is unavailable');
            return snapshot;
        }

        function refresh(snapshot) {
            const control = document.activeElement;
            const key = control.closest('[data-cart-line]')?.dataset.cartLine;
            const step = control.dataset.cartStep;
            const shouldFocus = control.matches('[name=quantity],[data-cart-step]');
            const result = snapshot.querySelector('[data-cart-message]');
            // Preserve newer edits (including an incomplete number) through a pending response.
            for (const row of cart.querySelectorAll('[data-cart-line]')) {
                const rowKey = row.dataset.cartLine;
                const current = field(row);
                const fresh = line(rowKey, snapshot);
                if (!fresh) continue;
                if (queue.pending.has(rowKey) || !current.validity.valid) {
                    field(fresh).value = current.value;
                    syncAvailability(fresh, field(fresh));
                    updateButtons(field(fresh));
                } else {
                    // A different row's successful save must not erase a rejected quantity.
                    const warning = row.querySelector('[data-cart-message]');
                    if (warning && fresh.dataset.quantity === row.dataset.quantity && fresh.dataset.issue === 'None') {
                        fresh.append(warning);
                    }
                }
            }
            cart.replaceWith(snapshot);
            cart = snapshot;
            page.dispatchEvent(new CustomEvent('cart:refreshed'));
            cart.inert = locked;
            const badgeParent = document.querySelector('.algara-cart-btn');
            if (badgeParent) {
                let badge = badgeParent.querySelector('.badge');
                if (!badge && Number(cart.dataset.cartCount)) {
                    badge = document.createElement('span');
                    badge.className = 'badge rounded-pill';
                    badgeParent.append(badge);
                }
                if (badge && Number(cart.dataset.cartCount)) badge.textContent = cart.dataset.cartCount;
                else badge?.remove();
            }

            const bar = formFor('restore');
            if (undo) {
                bar.hidden = false;
                const note = undo.rows.length === 1
                    ? cart.dataset.removed.replace('{0}', () => undo.rows[0].label)
                    : cart.dataset.cleared;
                bar.querySelector('[data-undo-message]').textContent = note;
                function hidden(name, value) {
                    const input = document.createElement('input');
                    input.type = 'hidden';
                    input.name = name;
                    input.value = value;
                    bar.append(input);
                }
                hidden('position', undo.position);
                undo.rows.forEach((entry, i) => {
                    const prefix = 'entries[' + i + '].';
                    hidden(prefix + 'ProductN', entry.product);
                    hidden(prefix + 'VariantN', entry.variant || '');
                    hidden(prefix + 'Quantity', entry.quantity);
                });
            }
            status.textContent = result?.textContent || bar.querySelector('[data-undo-message]').textContent;
            if (cart.dataset.result === 'Updated') status.textContent += ' ' + cart.dataset.subtotal;
            const row = key && line(key);
            if (!locked && row && shouldFocus) {
                const target = step && row.querySelector('[data-cart-step="' + step + '"]');
                (target && !target.disabled ? target : field(row)).focus({ preventScroll: true });
            }
            dock();
        }

        async function saveQuantity(key, quantity) {
            const form = formFor('update', key);
            if (!form) return false;
            const data = field(form);
            if (!data.validity.valid || data.value !== quantity) return false;
            const snapshot = await post(form);
            const row = line(key, snapshot);
            const saved = row?.dataset.quantity === String(Number(quantity));
            let warning = saved || queue.pending.has(key) ? null : snapshot.querySelector('[data-cart-message]');
            if (warning && row) {
                const issue = row.querySelector('.cart-line-error');
                if (issue?.textContent === warning.textContent) {
                    warning.remove();
                    warning = issue;
                } else {
                    warning.className = 'cart-line-error';
                    row.append(warning);
                }
            }
            refresh(snapshot);
            if (saved && !row.classList.contains('is-editing')) {
                const notice = row.querySelector('[data-cart-manufacture]');
                if (notice) status.textContent += ' ' + row.dataset.label + '. ' + notice.textContent.trim();
            }
            warning?.scrollIntoView({ block: 'nearest' });
            return saved;
        }

        function flush() {
            clearTimeout(timer);
            if (!error.hidden) return Promise.resolve(false);
            return queue.flush().catch(failure);
        }

        function change(input, immediate) {
            const row = input.closest('[data-cart-line]');
            const key = row.dataset.cartLine;
            row.querySelector('[data-cart-message]')?.remove();
            syncAvailability(row, input);
            updateButtons(input);
            if (!input.validity.valid) {
                queue.pending.delete(key);
                return;
            }
            queue.pending.set(key, input.value);
            clearTimeout(timer);
            if (immediate) flush();
            else timer = setTimeout(flush, 280);
        }

        async function command(action, key) {
            if (locked || !error.hidden) return;
            const invalid = cart.querySelector('input[name=quantity]:invalid');
            if (invalid && action === 'checkout') { invalid.reportValidity(); return; }
            locked = true;
            cart.inert = true;
            try {
                if (!await flush()) return;
                if (action === 'checkout') {
                    const checkout = cart.querySelector('[data-cart-checkout]');
                    if (checkout) window.location.assign(checkout.href);
                    return;
                }
                const form = formFor(action, key);
                if (!form) return;
                const before = Array.from(cart.querySelectorAll('[data-cart-line]'), row => ({ ...row.dataset }));
                const snapshot = await post(form);
                let focus;
                if (action === 'restore') {
                    const restored = undo.rows.every(item => line(item.cartLine, snapshot));
                    if (restored) {
                        if (undo.rows.length === 1) focus = line(undo.rows[0].cartLine, snapshot).querySelector('.cart-remove button');
                        else focus = snapshot.querySelector('.cart-clear');
                        undo = null;
                    }
                } else {
                    const removed = undoFor(before, key);
                    undo = removed && removed.rows.every(item => !line(item.cartLine, snapshot)) ? removed : null;
                }
                refresh(snapshot);
                cart.inert = false;
                const result = cart.querySelector('.cart-warning');
                if (result) result.scrollIntoView({ block: 'nearest' });
                else if (undo) formFor('restore').querySelector('button').focus();
                else (focus || cart.querySelector('#order-heading')).focus({ preventScroll: true });
            } catch {
                failure();
            } finally {
                locked = false;
                cart.inert = !error.hidden;
            }
        }

        page.addEventListener('input', event => {
            if (event.target.matches('input[name=quantity]')) change(event.target, false);
        });
        page.addEventListener('submit', event => {
            const form = event.target;
            const action = form.dataset.cartForm;
            if (!action) return;
            event.preventDefault();
            if (action === 'update') change(field(form), true);
            else if (action === 'clear') {
                confirmClear.returnValue = '';
                confirmClear.showModal();
            } else command(action, form.closest('[data-cart-line]')?.dataset.cartLine);
        });
        confirmClear.addEventListener('close', () => {
            if (confirmClear.returnValue === 'clear') command('clear');
        });
        page.addEventListener('click', event => {
            const target = event.target;
            if (target.closest('[data-cart-checkout]') && (queue.busy() || cart.querySelector('input:invalid'))) {
                event.preventDefault();
                command('checkout');
                return;
            }
            const step = target.closest('[data-cart-step]');
            if (step) {
                const input = field(step.form);
                if (step.dataset.cartStep === '-1') input.stepDown();
                else input.stepUp();
                change(input, false);
            }
            const sample = target.closest('[data-cart-swatch]');
            if (sample) document.getElementById(sample.getAttribute('aria-controls')).showModal();
        });
        page.classList.add('is-interactive');
        window.addEventListener('scroll', dock, { passive: true });
        window.addEventListener('resize', dock);
        dock();
    }

    if (typeof module !== 'undefined') module.exports = { edits, undoFor, syncAvailability };
    if (typeof document !== 'undefined' && window.fetch && window.HTMLDialogElement) {
        const page = document.querySelector('[data-cart-page]');
        if (page) mount(page);
    }
})();
