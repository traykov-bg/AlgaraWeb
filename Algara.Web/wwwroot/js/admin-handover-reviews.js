(() => {
    'use strict';
    const queue = document.querySelector('.hr-rows');
    const active = queue?.querySelector('[aria-current="true"]');
    if (active) {
        const offset = active.getBoundingClientRect().top - queue.getBoundingClientRect().top;
        if (offset < 0 || offset + active.offsetHeight > queue.clientHeight)
            queue.scrollTop += offset - 8;
    }

    const dialog = document.getElementById('hr-dialog');
    if (!dialog) return;
    const field = id => dialog.querySelector('#hr-' + id);
    const reason = field('reason');
    const action = field('action');
    const submit = field('decide');
    const choices = {
        Leave: {
            title: 'Остави без разписка',
            info: 'Посочете защо за това предаване не е нужна нова разписка. Складът, плащанията и отчетите се запазват. Можете да отворите прегледа отново.',
            label: 'Основание или данни за стар документ',
            button: 'Запази решението'
        },
        Defer: {
            title: 'Остави за сверка',
            info: 'Поръчката ще остане в „За преглед“. Бележката не променя документи, склад или плащания.',
            label: 'Какво остава да се провери?',
            button: 'Запази за сверка'
        },
        Reopen: {
            title: 'Нов преглед',
            info: 'Поръчката ще се върне в „За преглед“. Предишното основание се запазва в историята.',
            label: 'Причина за нов преглед',
            button: 'Отвори отново'
        }
    };
    let pending = false;
    function valid() {
        return !pending && dialog.open && Object.hasOwn(choices, action.value) &&
            reason.value.trim().length > 0 && reason.value.length <= reason.maxLength;
    }
    function refresh() {
        submit.disabled = !valid();
    }
    document.querySelectorAll('[data-review-action]').forEach(button => {
        button.addEventListener('click', () => {
            if (pending || dialog.open) return;
            const key = button.dataset.reviewAction;
            const choice = choices[key];
            if (!choice) return;
            action.value = key;
            field('title').textContent = choice.title;
            field('info').textContent = choice.info;
            field('label').textContent = choice.label;
            submit.textContent = choice.button;
            reason.value = key === 'Defer' ? reason.defaultValue : '';
            dialog.showModal();
            reason.focus();
            refresh();
        });
    });
    dialog.querySelectorAll('[data-hr-close]').forEach(button =>
        button.addEventListener('click', () => dialog.close()));
    reason.addEventListener('input', refresh);
    field('form').addEventListener('submit', event => {
        if (!valid()) {
            event.preventDefault();
            return;
        }
        pending = true;
        refresh();
    });
    window.addEventListener('pageshow', event => {
        if (event.persisted) {
            pending = false;
            if (dialog.open) dialog.close();
        }
    });
})();
