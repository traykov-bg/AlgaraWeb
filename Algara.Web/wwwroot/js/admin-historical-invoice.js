(() => {
    'use strict';
    const formats = { pdf: 'application/pdf', png: 'image/png', jpg: 'image/jpeg', jpeg: 'image/jpeg', webp: 'image/webp' };

    function validFile(file) {
        const ext = /\.(pdf|png|jpe?g|webp)$/i.exec(file?.name);
        return !!ext && file.size > 0 && file.size <= 5 * 1024 * 1024 &&
            formats[ext[1].toLowerCase()] === file.type?.toLowerCase();
    }

    function cents(value) {
        const parts = /^(\d{1,17})(?:[,.](\d{1,2}))?$/.exec(value);
        return parts ? (parts[1] + (parts[2] || '').padEnd(2, '0')).replace(/^0+(?=\d)/, '') : null;
    }

    function dateWithin(input) {
        const day = input.value;
        if (!/^\d{4}-\d\d-\d\d$/.test(day) || day < input.min || day > input.max) return false;
        const parsed = new Date(day + 'T00:00:00Z');
        return !Number.isNaN(parsed.valueOf()) && parsed.toISOString().slice(0, 10) === day;
    }

    function review(field, controls, amount) {
        const value = field.value;
        switch (field.name) {
            case 'reason':
            case 'note':
                if (!value.trim() || value.length > 400) return 'Посочете основание до 400 знака.';
                break;
            case 'methodN':
                if (!value) return 'Изберете начин на плащане.';
                break;
            case 'taxDate':
                if (!dateWithin(field)) return 'Изберете дата на данъчното събитие от предаването до днес.';
                break;
            case 'period':
                if (!/^\d{4}-(0[1-9]|1[0-2])$/.test(value) || value < field.min || value > field.max)
                    return 'Посочете период от месеца на предаването до текущия месец.';
                break;
            case 'number':
                if (!/^\d{10}$/.test(value) || value === '0000000000') return 'Въведете десетте цифри от оригинала.';
                break;
            case 'invoiceDate':
                if (!dateWithin(field)) return 'Въведете дата на оригинала от предаването до днес.';
                if (controls.taxDate.value > value) return 'Оригиналът предхожда данъчното събитие. Сверете датите.';
                break;
            case 'amount':
                if (cents(value) !== amount) return 'Сумата от оригинала трябва да съвпада с общата сума по разписката.';
                break;
            case 'original':
                if (!validFile(field.files[0])) return 'Прикачете оригинал в PDF, JPEG, PNG или WebP до 5 MB.';
                break;
        }
        return '';
    }

    function attachment(form, input, changed) {
        const find = name => form.querySelector('[data-' + name + ']');
        const panel = find('attachment'), name = find('file-name'), caption = name.textContent;
        const preview = find('file-preview'), remove = find('file-remove');
        let url;
        function clear() {
            if (url) URL.revokeObjectURL(url);
            url = null;
            preview.removeAttribute('href');
            preview.hidden = true;
        }
        function refresh() {
            clear();
            const file = input.files[0];
            name.textContent = file?.name || caption;
            remove.hidden = !file;
            panel.classList.toggle('attached', validFile(file));
            if (validFile(file) && typeof URL.createObjectURL === 'function') {
                url = URL.createObjectURL(file);
                preview.href = url;
                preview.hidden = false;
            }
        }
        panel.classList.add('enhanced');
        input.classList.add('visually-hidden');
        input.addEventListener('change', refresh);
        remove.addEventListener('click', () => {
            input.value = '';
            refresh();
            changed();
            input.focus();
        });
        window.addEventListener('pagehide', clear);
        window.addEventListener('pageshow', event => { if (event.persisted) refresh(); });
        refresh();
    }

    function bind(form) {
        const submit = form.querySelector('[type=submit]');
        const status = form.querySelector('[data-hi-status]');
        const fields = [...form.querySelectorAll('input:not([type=hidden]):not([type=checkbox]),select,textarea')];
        const checks = [...form.querySelectorAll('input[type=checkbox]')];
        const touched = new Set();
        const values = () => fields.map(field => field.name === 'original' ? field.files[0] : field.value);
        let pending = false;
        let confirmed = null;

        function validate() {
            if (!confirmed || values().some((value, i) => value !== confirmed[i]))
                checks.forEach(check => { check.checked = false; });
            let valid = true;
            let warning = '';
            for (const field of fields) {
                const error = review(field, form.elements, form.dataset.cents);
                field.setCustomValidity(error);
                field.setAttribute('aria-invalid', String(!!error && touched.has(field)));
                if (error) {
                    valid = false;
                    if (touched.has(field)) warning ||= error;
                }
            }
            if (status.textContent !== warning) status.textContent = warning;
            submit.disabled = pending || !valid || checks.some(check => !check.checked);
        }
        function changed() {
            confirmed = null;
            validate();
        }
        for (const field of fields) {
            field.addEventListener('input', changed);
            field.addEventListener('change', () => { touched.add(field); changed(); });
            field.addEventListener('blur', () => { touched.add(field); validate(); });
        }
        for (const check of checks) check.addEventListener('change', () => {
            fields.forEach(field => touched.add(field));
            confirmed = values();
            validate();
        });
        if (form.elements.original) attachment(form, form.elements.original, changed);
        form.addEventListener('submit', event => {
            fields.forEach(field => touched.add(field));
            validate();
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
                changed();
            }
        });
        changed();
    }

    if (typeof module !== 'undefined') module.exports = { bind, review, cents, validFile };
    if (typeof document !== 'undefined')
        document.querySelectorAll('#hi-editor,#hi-confirm-form,#hi-defer-form').forEach(bind);
})();
