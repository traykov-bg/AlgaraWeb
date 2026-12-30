(() => {
    const forms = () => document.querySelectorAll('.admin-main form[method="post"]');
    const fields = form => [...form.querySelectorAll('input:not([type="hidden"], [data-settings-search]), [data-settings-field], select:not([data-settings-search]), textarea')];
    const value = field => ['checkbox', 'radio'].includes(field.type) ? field.checked : field.value;
    const initial = new WeakMap();
    const dirty = form => fields(form).some(field => initial.has(field) && value(field) !== initial.get(field));
    let submitting = null;
    function watch(form) {
        if (initial.has(form)) return;
        initial.set(form, true);
        for (const field of fields(form)) initial.set(field, value(field));
        if (form.hasAttribute('data-order-documents')) {
            const stock = form.querySelector('#StockDocumentsEnabled');
            const accounting = form.querySelector('#AccountingDocumentsEnabled');
            const update = () => {
                if (submitting === form) submitting = null;
                if (!stock.checked) accounting.checked = false;
                accounting.disabled = !stock.checked;
                const mode = accounting.checked ? '2' : stock.checked ? '1' : '0';
                for (const hint of form.querySelectorAll('[data-doc-modes]'))
                    hint.hidden = !hint.dataset.docModes.split(' ').includes(mode);
            };
            form.addEventListener('change', update);
            window.addEventListener('pageshow', update);
            update();
        }
        if (form.hasAttribute('data-smtp-settings')) {
            const check = document.querySelector('[data-smtp-check]');
            const hint = document.querySelector('[data-smtp-hint]');
            const disabled = check.disabled, message = hint.textContent;
            const update = () => {
                const modified = dirty(form);
                check.disabled = disabled || modified;
                hint.textContent = modified ? 'Запазете промените преди проверка.' : message;
            };
            form.addEventListener('input', update);
            form.addEventListener('change', update);
        }
        if (form.hasAttribute('data-service-assignments')) {
            const selects = form.querySelectorAll('select');
            form.addEventListener('change', () => {
                const seen = new Set();
                for (const select of selects) {
                    select.setCustomValidity(select.value && seen.has(select.value) ? form.dataset.serviceAssignments : '');
                    if (select.value) seen.add(select.value);
                }
            });
        }
        form.addEventListener('change', event => {
            const section = event.target.closest('.cfg-ship');
            if (!section || (!event.target.closest('.cfg-switch') && event.target.id !== 'Econt_UseSandbox')) return;
            const enabled = section.querySelector('.cfg-switch input').checked;
            const sandbox = section.querySelector('#Econt_UseSandbox')?.value === 'true';
            const status = section.querySelector('.cfg-status');
            status.classList.toggle('on', enabled);
            status.textContent = enabled ? sandbox ? 'Тестова система' : 'Включено' : 'Изключено';
        }, true);
        form.addEventListener('invalid', event => {
            const section = event.target.closest('.cfg-ship');
            if (section) section.open = true;
        }, true);
        // A native submit must not silently discard another edited row.
        form.addEventListener('submit', event => {
            if (event.defaultPrevented) return;
            submitting = form;
            // This full-page save can start navigating after the next browser task.
            if (!form.hasAttribute('data-order-documents'))
                setTimeout(() => { submitting = null; }, 0);
        });
    }
    // A successful inline save replaces only the saved forms. Never reset a neighbouring draft.
    const init = () => { for (const form of forms()) watch(form); };
    init();
    window.algaraSettings = { init, dirty };
    window.addEventListener('beforeunload', event => {
        if ([...forms()].some(form => form !== submitting && dirty(form))) {
            event.preventDefault();
            event.returnValue = true;
        }
    });
})();
