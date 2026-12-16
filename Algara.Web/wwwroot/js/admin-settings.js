(() => {
    const forms = [...document.querySelectorAll('.admin-main form[method="post"]')];
    const fields = forms.flatMap(form => [...form.querySelectorAll('input:not([type="hidden"]), select, textarea')]);
    const value = field => ['checkbox', 'radio'].includes(field.type) ? field.checked : field.value;
    const initial = new Map(fields.map(field => [field, value(field)]));
    const changed = field => value(field) !== initial.get(field);
    let submitting = null;
    for (const form of forms) {
        if (form.hasAttribute('data-smtp-settings')) {
            const check = document.querySelector('[data-smtp-check]');
            const hint = document.querySelector('[data-smtp-hint]');
            const disabled = check.disabled, message = hint.textContent;
            const update = () => {
                const dirty = fields.some(field => field.form === form && changed(field));
                check.disabled = disabled || dirty;
                hint.textContent = dirty ? 'Запазете промените преди проверка.' : message;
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
            if (!section || !event.target.closest('.cfg-switch')) return;
            const status = section.querySelector('.cfg-status');
            status.classList.toggle('on', event.target.checked);
            status.textContent = event.target.checked ? 'Включено' : 'Изключено';
        }, true);
        form.addEventListener('invalid', event => {
            const section = event.target.closest('.cfg-ship');
            if (section) section.open = true;
        }, true);
    }
    // Each payment method is saved independently. A submit must not silently discard another edited row.
    for (const form of forms) {
        form.addEventListener('submit', event => {
            if (event.defaultPrevented) return;
            submitting = form;
            setTimeout(() => { submitting = null; }, 0);
        });
    }
    window.addEventListener('beforeunload', event => {
        if (fields.some(field => field.form !== submitting && changed(field))) {
            event.preventDefault();
            event.returnValue = true;
        }
    });
})();
