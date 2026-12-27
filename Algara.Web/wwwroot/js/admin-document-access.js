(function () {
    'use strict';
    const editor = document.querySelector('[data-role-editor]');
    const preview = editor?.querySelector('[data-access-preview]');
    if (!preview) return;
    const operation = preview.querySelector('[data-access-operation]');
    const status = preview.querySelector('[data-access-result]');
    const facts = preview.querySelectorAll('[data-check]');
    const titles = new Map([...operation.options].map(o => [o.value, o.textContent]));
    titles.set('Orders.Create', 'Служебно създаване на поръчки');

    function refresh() {
        const keys = new Set([...editor.querySelectorAll('[name="PermissionKeys"]:checked')].map(i => i.value));
        for (const extra of preview.querySelectorAll('[data-extra-role]:checked'))
            for (const key of extra.dataset.extraRole.split(' ')) keys.add(key);
        for (const label of facts) {
            const allowed = keys.has(label.dataset.check);
            label.dataset.allowed = String(allowed);
            label.textContent = titles.get(label.dataset.check) + (allowed ? ' · Да' : ' · Не');
        }
        const missing = operation.value.split(' ').filter(k => !keys.has(k));
        status.dataset.allowed = String(!missing.length);
        status.textContent = missing.length ? 'Нужни права · ' + missing.map(k => titles.get(k) || k).join(', ') : 'Разрешено';
    }

    editor.addEventListener('change', refresh);
    editor.querySelector('[data-role-defaults]')?.addEventListener('click', refresh);
    editor.querySelector('form')?.addEventListener('submit', event => {
        const changes = [...editor.querySelectorAll('[name="PermissionKeys"]')]
            .filter(input => titles.has(input.value) && input.defaultChecked !== input.checked)
            .map(input => (input.checked ? '+ ' : '− ') + titles.get(input.value));
        if (changes.length && !window.confirm('Промените ще важат за всички служители с тази роля.\n\n' +
            changes.join('\n') + '\n\nДа запазя ли правата?')) event.preventDefault();
    });
    preview.hidden = false;
    refresh();
})();
