(() => {
    'use strict';

    // Load the regular catalog form in a separate dialog. The receipt form stays
    // intact, including its lines and any unsaved payment or delivery details.
    document.addEventListener('click', event => {
        const link = event.target.closest('[data-sale-new]');
        if (!link || event.ctrlKey || event.shiftKey || event.metaKey || !window.HTMLDialogElement) return;
        event.preventDefault();

        const dialog = document.createElement('dialog');
        dialog.className = 'sale-new-recipient';
        dialog.setAttribute('aria-label', 'Нов получател');
        const panel = document.createElement('div');
        const message = document.createElement('p');
        message.setAttribute('role', 'status');
        const close = document.createElement('button');
        close.type = 'button';
        close.className = 'btn-close';
        close.setAttribute('aria-label', 'Затвори');
        dialog.append(close, message, panel);
        document.body.append(dialog);

        let saving = false;
        function dismiss() {
            if (saving) return;
            if (panel.querySelector('[data-dirty="true"]') &&
                !window.confirm('Да затворя ли без запис на получателя?')) return;
            dialog.close();
        }
        function choose(recipient) {
            dialog.close();
            link.dispatchEvent(new CustomEvent('sale-recipient-created', { detail: recipient }));
        }
        async function load(form) {
            if (saving) return;
            saving = !!form;
            message.textContent = saving ? 'Записване…' : 'Зареждане…';
            const save = form?.querySelector('[type="submit"]');
            if (save) save.disabled = true;
            try {
                const response = await fetch(link.href, {
                    method: form ? 'POST' : 'GET',
                    cache: 'no-store', headers: { 'X-Requested-With': 'XMLHttpRequest' },
                    body: form ? new FormData(form) : null
                });
                if (!dialog.open) return;
                if (!response.ok || response.redirected) throw new Error();
                if (form && response.headers.get('Content-Type')?.includes('application/json')) {
                    const recipient = await response.json();
                    if (!recipient?.n || !recipient.name) throw new Error();
                    choose(recipient);
                    return;
                }
                const result = new DOMParser().parseFromString(await response.text(), 'text/html');
                const sheet = result.querySelector('[data-partner-page]');
                if (!sheet?.querySelector('[data-partner-edit]')) throw new Error();
                panel.replaceChildren(sheet);
                sheet.dispatchEvent(new CustomEvent('partner-editor-open', { bubbles: true }));
                message.textContent = '';
                dialog.scrollTop = 0;
                sheet.querySelector(form ? 'h2' : '[name="SiteName"]')?.focus();
            } catch {
                message.textContent = form
                    ? 'Неуспешна връзка при запис. Проверете в „Контрагенти“ преди повторен опит.'
                    : 'Формата не се зареди. Проверете достъпа си и опитайте отново.';
            } finally {
                saving = false;
                if (save) save.disabled = false;
            }
        }
        dialog.addEventListener('close', () => dialog.remove(), { once: true });
        dialog.addEventListener('cancel', e => { e.preventDefault(); dismiss(); });
        close.addEventListener('click', dismiss);
        panel.addEventListener('click', e => {
            if (saving) { e.preventDefault(); return; }
            const match = e.target.closest('[data-sale-match]');
            if (match) choose({ n: match.dataset.saleMatch, name: match.dataset.name });
            if (e.target.closest('[data-discard-changes]')) { e.preventDefault(); dismiss(); }
        });
        panel.addEventListener('submit', e => {
            e.preventDefault();
            load(e.target);
        });
        dialog.showModal();
        load();
    });
})();
