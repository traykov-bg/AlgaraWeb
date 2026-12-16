// Progressive enhancement of the authorized forms in the customer's Access tab.
const adminUserAccess = (() => {
    'use strict';
    const pageSize = 5;
    const controls = new WeakMap();

    function paging(list) {
        const rows = [...list.querySelectorAll('[data-session], [data-mail-entry]')];
        const pager = list.querySelector('[data-access-pager]');
        if (!pager || !rows.length) return null;
        const filters = list.querySelector('[data-session-filters]');
        const empty = document.createElement('p');
        empty.textContent = 'Няма сесии за избрания филтър.';
        pager.before(empty);
        const count = document.createElement('span');
        count.setAttribute('role', 'status');
        const actions = document.createElement('div');
        actions.className = 'ca-actions';
        pager.append(count, actions);
        function arrow(label, direction, delta) {
            const button = document.createElement('button');
            button.className = 'ca-icon';
            button.type = 'button';
            button.setAttribute('aria-label', label);
            const icon = document.createElement('i');
            icon.className = 'bi bi-chevron-' + direction;
            icon.setAttribute('aria-hidden', 'true');
            button.append(icon);
            button.addEventListener('click', () => {
                update(filter, start + delta);
                if (button.disabled) (button === next ? previous : next).focus({ preventScroll: true });
                list.closest('.ca-body').scrollTop = 0;
            });
            actions.append(button);
            return button;
        }
        let filter, start;
        const previous = arrow('Предишна страница', 'left', -pageSize);
        const next = arrow('Следваща страница', 'right', pageSize);
        function update(key, offset) {
            filter = key || (rows.some(row => row.dataset.session === 'active') ? 'active' : 'all');
            for (const button of list.querySelectorAll('[data-filter]')) {
                button.setAttribute('aria-pressed', button.dataset.filter === filter);
            }
            const matching = rows.filter(row => filter === 'all' || row.dataset.session === filter);
            const total = matching.length;
            start = Math.min(Math.max(0, offset || 0), Math.floor(Math.max(total - 1, 0) / pageSize) * pageSize);
            const visible = new Set(matching.slice(start, start + pageSize));
            for (const row of rows) row.hidden = !visible.has(row);
            empty.hidden = total > 0;
            pager.hidden = total <= pageSize;
            count.textContent = `${start + 1} – ${start + visible.size} от ${total}`;
            previous.disabled = !start;
            next.disabled = start + pageSize >= total;
        }
        if (filters) {
            filters.hidden = false;
            for (const button of filters.querySelectorAll('[data-filter]')) {
                button.addEventListener('click', () => update(button.dataset.filter, 0));
            }
        }
        return { update, position: () => ({ filter, start }) };
    }

    // Move the existing forms, including the original account and session versions.
    function prepareItem(details, open) {
        const summary = details.querySelector('summary');
        const button = document.createElement('button');
        button.type = 'button';
        button.className = summary.className;
        button.setAttribute('aria-haspopup', 'dialog');
        button.append(...summary.childNodes);
        const name = details.dataset.accessItem;
        const body = details.querySelector('[data-access-body]');
        const title = summary.dataset.title || button.querySelector('strong').textContent;
        const icon = summary.dataset.icon || [...button.querySelector('i').classList].find(c => c.startsWith('bi-'));
        const steps = new Map();
        let initial;
        for (const source of body.querySelectorAll('details[data-access-step]')) {
            const key = source.dataset.accessStep;
            if (source.open) initial = key;
            const step = document.createElement('div');
            step.dataset.accessStep = key;
            const heading = document.createElement('h3');
            heading.textContent = source.querySelector('summary').textContent;
            step.append(heading, source.querySelector('form'));
            source.remove();
            body.append(step);
            steps.set(key, step);
        }
        const list = body.querySelector('[data-access-list]');
        const pages = list && paging(list);
        for (const action of body.querySelectorAll('[data-step-open], [data-step-cancel]')) action.hidden = false;
        button.addEventListener('click', () => open({ name }));
        details.replaceWith(button);
        body.hidden = true;
        return { name, title, icon, button, body, steps, initial, list, pages };
    }

    function attach(dossier, overview, roles) {
        if (roles) overview.querySelector('.ca-account').append(roles);
        const dialog = overview.querySelector('.ca-dialog');
        if (typeof dialog?.showModal !== 'function') return;
        const container = dialog.querySelector('.ca-body');
        const feedback = dialog.querySelector('.ca-feedback');
        const close = dialog.querySelector('[data-access-close]');
        const items = new Map();
        let item, step, failed;
        dialog.querySelector('#access-account').textContent =
            [dossier.dataset.name, overview.dataset.email].filter(Boolean).join(' · ');
        for (const details of overview.querySelectorAll('details[data-access-item]')) {
            const part = prepareItem(details, open);
            if (details.open) failed = { name: part.name, step: part.initial };
            items.set(part.name, part);
            container.append(part.body);
        }
        const mode = dialog.querySelector('[name="Mode"]');
        if (mode) {
            const describe = () => {
                for (const text of dialog.querySelectorAll('[data-mode]')) text.hidden = text.dataset.mode !== mode.value;
            };
            mode.addEventListener('change', describe);
            describe();
        }
        function showStep(key) {
            step = item.steps.has(key) ? key : null;
            if (item.list) item.list.hidden = !!step;
            for (const [id, node] of item.steps) node.hidden = id !== step;
            feedback.replaceChildren();
            container.scrollTop = 0;
        }
        function open({ name, step: key, filter, start }, messages = []) {
            item = items.get(name);
            if (!item || !dialog.isConnected) return false;
            for (const entry of items.values()) entry.body.hidden = entry !== item;
            dialog.querySelector('#access-heading').textContent = item.title;
            dialog.querySelector('.ca-head .ca-symbol').className = 'bi ca-symbol ' + item.icon;
            item.pages?.update(filter, start);
            showStep(key);
            feedback.append(...messages);
            // Keep a single close button in the header when displaying confirmation.
            for (const dismiss of feedback.querySelectorAll('.btn-close')) {
                dismiss.parentElement.classList.remove('alert-dismissible');
                dismiss.remove();
            }
            dialog.showModal();
            if (feedback.childElementCount) {
                feedback.tabIndex = -1;
                feedback.focus({ preventScroll: true });
            } else close.focus({ preventScroll: true });
            return true;
        }
        function cancel() {
            if (dossier.inert) return;
            if (!step) return dialog.close();
            const prior = step;
            item.steps.get(prior).querySelector('form').reset();
            showStep(null);
            const origin = [...item.body.querySelectorAll('[data-step-open]')].find(b => b.dataset.stepOpen === prior);
            (origin && !origin.closest('[hidden]') ? origin : close).focus();
        }
        dialog.addEventListener('click', event => {
            if (dossier.inert) return;
            const action = event.target.closest('[data-step-open]');
            if (action) {
                showStep(action.dataset.stepOpen);
                item.steps.get(step).querySelector('textarea').focus({ preventScroll: true });
            } else if (event.target.closest('[data-step-cancel]')) cancel();
            else if (event.target.closest('[data-access-close]')) dialog.close();
            else if (event.target === dialog) {
                const r = dialog.getBoundingClientRect();
                if (event.clientX < r.left || event.clientX > r.right || event.clientY < r.top || event.clientY > r.bottom)
                    dialog.close();
            }
        });
        dialog.addEventListener('cancel', event => {
            event.preventDefault();
            cancel();
        });
        dialog.addEventListener('close', () => {
            for (const input of dialog.querySelectorAll('input[type="password"]')) input.value = '';
            if (!dialog.open && dialog.isConnected) item.button.focus({ preventScroll: true });
        });
        controls.set(dossier, { dialog, open, failed, capture: () => ({
            name: item.name, step, ...item.pages?.position()
        }) });
    }

    function capture(dossier) {
        const api = controls.get(dossier);
        return api?.dialog.open ? api.capture() : null;
    }

    function resume(dossier, state) {
        const api = controls.get(dossier);
        if (!api) return false;
        const error = dossier.querySelector('.validation-summary-errors');
        const previous = state || api.failed;
        if (!previous || (!error && !['sessions', 'emails'].includes(previous.name))) return false;
        const notice = dossier.querySelector('[data-client-feedback]');
        if (error) {
            // MVC also lists field errors in the summary. Show each message once.
            const summary = new Set([...error.querySelectorAll('li')].map(li => li.textContent.trim()));
            for (const field of dossier.querySelectorAll('.ca-dialog .field-validation-error')) {
                if (summary.has(field.textContent.trim())) field.hidden = true;
            }
        }
        const next = error ? previous : { ...previous, step: null, start: 0 };
        return api.open(next, error ? [error] : [...notice.children]);
    }

    return { attach, capture, resume };
})();
