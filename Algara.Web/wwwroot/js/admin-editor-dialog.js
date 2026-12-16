(() => {
    'use strict';
    const dialog = document.querySelector('dialog.admin-editor');
    if (!dialog?.showModal) return;
    const content = dialog.querySelector('.admin-editor-content');
    const status = dialog.querySelector('.admin-editor-status');
    const heading = dialog.querySelector('#admin-editor-heading');
    const back = dialog.querySelector('[data-admin-back]');
    const stack = [];
    let opening;
    const cancelOpening = () => {
        opening?.abort();
        opening = null;
    };

    // Keep parent forms detached while editing a child. This preserves unsaved input,
    // file selections, focus and handlers without duplicate field IDs in the page.
    const display = frame => {
        dialog.dataset.size = frame.size;
        heading.textContent = frame.title;
        status.textContent = '';
        back.hidden = stack.length < 2;
        content.replaceChildren(frame.root);
        if (!dialog.open) dialog.showModal();
        dialog.scrollTop = frame.scroll || 0;
        (frame.focus || heading).focus({ preventScroll: true });
    };
    const push = frame => {
        const previous = stack.at(-1);
        if (previous) {
            previous.scroll = dialog.scrollTop;
            previous.focus = document.activeElement;
        }
        frame.controller ??= new AbortController();
        stack.push(frame);
        display(frame);
    };
    const pop = () => {
        const frame = stack.pop();
        frame.controller.abort();
        if (frame.preview) frame.preview.append(frame.root);
    };
    const close = all => {
        cancelOpening();
        if (!stack.length) return;
        if (content.hasAttribute('aria-busy') || content.querySelector('[aria-busy="true"]')) {
            status.textContent = 'Изчакайте текущата операция да завърши.';
            status.scrollIntoView({ block: 'nearest' });
            return;
        }
        do { pop(); } while (all && stack.length);
        if (stack.length) display(stack.at(-1));
        else {
            content.replaceChildren();
            dialog.close();
        }
    };
    const renderResponse = async (frame, response) => {
        const doc = new DOMParser().parseFromString(await response.text(), 'text/html');
        if (frame.controller.signal.aborted) return;
        const source = doc.querySelector('[data-admin-editor]');
        if (!source) throw Error();
        source.querySelectorAll('script:not([type="application/json"]), link[rel="stylesheet"]').forEach(node => node.remove());
        const refreshing = stack.at(-1) === frame;
        if (refreshing) {
            frame.controller.abort();
            frame.controller = new AbortController();
        }
        frame.title = frame.fixedTitle || source.dataset.adminEditor || doc.querySelector('h1')?.textContent || frame.title;
        frame.root = document.importNode(source, true);
        frame.focus = null;
        if (refreshing) display(frame);
        else push(frame);
        document.dispatchEvent(new CustomEvent('admin:editor', {
            detail: { root: frame.root, signal: frame.controller.signal }
        }));
        const error = frame.root.querySelector('.input-validation-error, .validation-summary-errors');
        if (error && !frame.root.querySelector('form[data-offer-form]')) {
            if (error.tabIndex < 0) error.tabIndex = -1;
            error.focus();
            error.scrollIntoView({ block: 'center' });
        }
    };
    const openEditor = async link => {
        const href = link.href;
        const existing = stack.findIndex(frame => frame.href === href);
        if (existing >= 0) {
            if (existing < stack.length - 1) {
                while (stack.length > existing + 1) pop();
                display(stack[existing]);
            }
            return;
        }
        // Keep the list or parent editor in place until the complete child is ready.
        // Only the latest request may open a window or fall back to navigation.
        opening = new AbortController();
        const frame = { href, controller: opening, size: link.dataset.adminOpen, fixedTitle: link.dataset.adminTitle,
            title: link.dataset.adminTitle || link.textContent.trim() };
        const { signal } = frame.controller;
        const busy = setTimeout(() => link.setAttribute('aria-busy', 'true'), 250);
        const clear = () => {
            clearTimeout(busy);
            link.removeAttribute('aria-busy');
        };
        signal.addEventListener('abort', clear, { once: true });
        try {
            // Only reuse the tagged fragment of an authorized same-origin GET.
            // Submit its original Razor form normally, including the antiforgery token.
            const response = await fetch(href, { signal, mode: 'same-origin', cache: 'no-store' });
            if (!response.ok || response.redirected) throw Error();
            await renderResponse(frame, response);
        } catch {
            if (!signal.aborted) location.assign(href);
        } finally {
            if (opening === frame.controller) opening = null;
            signal.removeEventListener('abort', clear);
            if (!signal.aborted) clear();
        }
    };
    const preview = details => {
        const root = details.querySelector('[data-admin-preview-body]');
        details.open = false;
        push({ preview: details, root, size: details.dataset.adminPreview, title: details.dataset.adminTitle });
    };
    dialog.addEventListener('cancel', event => { event.preventDefault(); close(false); });
    document.addEventListener('keydown', event => {
        if (event.key === 'Escape' && opening) {
            event.preventDefault();
            cancelOpening();
        }
    });
    document.addEventListener('submit', cancelOpening, true);
    // Keep inquiry validation and intermediate steps inside the current dialog. Never retry a failed POST.
    dialog.addEventListener('submit', async event => {
        if (event.defaultPrevented) return;
        if (content.hasAttribute('aria-busy')) { event.preventDefault(); return; }
        const form = event.target;
        const button = event.submitter;
        const inquiry = form.matches?.('form[data-offer-form]');
        if (!button || (!inquiry && !button.hasAttribute('data-admin-refresh')) || form.method !== 'post') return;
        const action = button.hasAttribute('formaction') ? button.formAction : form.action;
        if (new URL(action).origin !== location.origin) return;
        event.preventDefault();
        const frame = stack.at(-1);
        frame.scroll = dialog.scrollTop;
        const fields = new FormData(form, button);
        const body = form.enctype === 'multipart/form-data' ? fields : new URLSearchParams(fields);
        content.setAttribute('aria-busy', 'true');
        content.inert = true;
        status.textContent = '';
        try {
            const staffSave = button.value === 'submit' && form.matches?.('form[data-staff-editor]');
            const headers = inquiry || staffSave ? { 'X-Algara-Editor': inquiry ? 'inquiry' : 'staff-order' } : {};
            const response = await fetch(action, { method: 'POST', body, headers, mode: 'same-origin', signal: frame.controller.signal });
            if (response.redirected) { location.assign(response.url); return; }
            if ((inquiry || staffSave) && response.status === 204) {
                if (inquiry && document.querySelector('[data-inquiry-list]')) location.reload();
                else location.assign(response.headers.get('Location'));
                return;
            }
            if (!response.ok && !(inquiry && response.status === 409)) throw Error();
            content.inert = false;
            await renderResponse(frame, response);
        } catch {
            status.textContent = 'Неуспешно обновяване. Проверете въведените данни и опитайте отново.';
            status.scrollIntoView({ block: 'nearest' });
        } finally {
            content.inert = false;
            content.removeAttribute('aria-busy');
        }
    });
    document.addEventListener('click', event => {
        if (event.defaultPrevented || event.button || event.ctrlKey || event.metaKey || event.altKey || event.shiftKey) return;
        cancelOpening();
        const target = event.target;
        if (dialog.contains(target)) {
            const step = target.closest('[data-admin-step]');
            const active = stack.at(-1)?.preview;
            if (step && active) {
                const items = Array.from(active.parentElement.querySelectorAll('details[data-admin-step-item]'))
                    .filter(item => item === active || item.dataset.adminStepItem === 'active');
                const index = (items.indexOf(active) + Number(step.dataset.adminStep) + items.length) % items.length;
                pop();
                preview(items[index]);
                return;
            }
            const dismiss = target.closest('[data-admin-dismiss]');
            if (dismiss || target.closest('[data-admin-close], [data-admin-back]')) {
                event.preventDefault();
                close(!!dismiss);
                return;
            }
        }
        const link = target.closest('a[data-admin-open]');
        const summary = target.closest('details[data-admin-preview] > summary');
        if (link && !link.target && link.origin === location.origin) {
            event.preventDefault();
            openEditor(link);
        } else if (summary) {
            event.preventDefault();
            preview(summary.parentElement);
        }
    });
})();
