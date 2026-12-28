(() => {
    'use strict';
    const queue = document.querySelector('.hr-rows');
    const active = queue?.querySelector('[aria-current="true"]');
    if (active) {
        const offset = active.getBoundingClientRect().top - queue.getBoundingClientRect().top;
        if (offset < 0 || offset + active.offsetHeight > queue.clientHeight)
            queue.scrollTop += offset - 8;
    }

    const dateForm = document.getElementById('hr-date-form');
    if (dateForm) setupDeliveryDate(dateForm);

    function setupDeliveryDate(form) {
        const get = id => form.querySelector('#hr-' + id);
        const byEvent = form.querySelector('input[value="Event"]');
        const other = form.querySelector('input[value="Other"]');
        const actual = get('actual');
        const reason = get('date-reason');
        const verified = get('verified');
        const submit = get('date-save');
        const display = iso => iso.split('-').reverse().join('.');
        let touchedDate = false;
        let touchedReason = false;
        let confirmed = null;
        let pending = false;

        function refresh() {
            const manual = other.checked;
            get('custom-date').hidden = !manual;
            actual.disabled = !manual;
            actual.required = manual;
            const day = manual ? actual.value : byEvent?.dataset.day;
            const validDay = manual !== !!byEvent?.checked && !!day &&
                day >= actual.min && day <= actual.max && (!manual || actual.validity.valid);
            const validReason = reason.value.trim().length > 0 && reason.value.length <= reason.maxLength;
            const badDate = manual && !validDay && (!!day || touchedDate);
            const message = get('date-error');
            message.hidden = !badDate;
            message.textContent = !badDate ? '' : !day ? 'Въведете валидна дата.' :
                'Изберете дата от ' + display(actual.min) + ' г. до ' + display(actual.max) + ' г.';
            actual.setAttribute('aria-invalid', String(badDate));
            const badReason = touchedReason && !validReason;
            get('date-reason-error').hidden = !badReason;
            reason.setAttribute('aria-invalid', String(badReason));
            const preview = validDay ? display(day) : 'Изберете дата';
            if (get('date-preview').textContent !== preview) get('date-preview').textContent = preview;
            get('confirm-day').textContent = validDay ? 'на ' + display(day) + ' г.' : 'на избраната дата.';
            verified.disabled = !validDay;
            // Autofill and page restoration may change fields without firing an input event.
            if (!validDay || !confirmed || confirmed.manual !== manual || confirmed.day !== day ||
                confirmed.reason !== reason.value) verified.checked = false;
            submit.disabled = pending || !validDay || !validReason || !verified.checked;
        }

        function edited() {
            confirmed = null;
            refresh();
        }
        for (const source of [byEvent, other]) {
            source?.addEventListener('change', () => {
                actual.value = '';
                touchedDate = false;
                edited();
                if (other.checked) actual.focus();
            });
        }
        for (const input of [actual, reason]) {
            input.addEventListener('input', edited);
            input.addEventListener('change', edited);
            input.addEventListener('blur', () => {
                if (input === actual) touchedDate = true;
                else touchedReason = true;
                refresh();
            });
        }
        verified.addEventListener('change', () => {
            touchedReason = true;
            confirmed = verified.checked ? {
                manual: other.checked, day: other.checked ? actual.value : byEvent?.dataset.day,
                reason: reason.value
            } : null;
            refresh();
        });
        form.addEventListener('submit', event => {
            touchedDate = touchedReason = true;
            refresh();
            if (submit.disabled) {
                event.preventDefault();
                return;
            }
            pending = true;
            submit.disabled = true;
        });
        window.addEventListener('pageshow', event => {
            if (event.persisted) {
                pending = false;
                edited();
            }
        });
        refresh();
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
            field('info').textContent = key === 'Defer' && dateForm
                ? 'Датата на доставка ще остане празна. Поръчката ще остане в „За преглед“ до уточняване на датата.'
                : choice.info;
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
