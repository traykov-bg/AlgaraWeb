(() => {
    'use strict';

    function cents(value) {
        const parts = /^(\d{1,12})(?:[,.](\d{1,2}))?$/.exec(value);
        return parts ? Number(parts[1]) * 100 + Number((parts[2] || '').padEnd(2, '0')) : null;
    }

    function breakdown(value) {
        const amount = cents(value);
        if (amount === null) return null;
        const net = Math.round(amount * 5 / 6);
        return { amount, net, vat: amount - net };
    }

    const money = n => (n / 100).toFixed(2).replace('.', ',');
    const formats = { pdf: 'application/pdf', png: 'image/png', jpg: 'image/jpeg', jpeg: 'image/jpeg', webp: 'image/webp' };
    function fileType(file) {
        const match = /\.(pdf|png|jpe?g|webp)$/i.exec(file.name);
        const expected = match && formats[match[1].toLowerCase()];
        return expected && file.type?.toLowerCase() === expected ? expected : null;
    }

    function bind(form) {
        const find = key => form.querySelector(key);
        const field = name => form.elements.namedItem(name);
        const number = field('number'), date = field('invoiceDate'), amount = field('amount');
        const file = field('original'), confirm = field('confirmed');
        const expected = cents(form.dataset.expected);
        const checkUrl = form.dataset.checkNumber;
        const previousError = form.closest('.external-editor')?.querySelector?.('[data-registration-error]');
        const status = find('[data-check]'), submit = find('[type=submit]');
        const attachment = find('[data-attachment]'), preview = find('[data-file-preview]');
        const remove = find('[data-file-remove]'), caption = find('[data-file-name]');
        const originalLabel = caption.textContent;
        const errors = new Map();
        let url, lookup;

        const validNumber = value => /^\d{10}$/.test(value) && value !== '0000000000';

        async function checkNumber() {
            const value = number.value;
            lookup = null;
            if (!checkUrl || !validNumber(value)) return;
            const current = lookup = { pending: true };
            try {
                const response = await fetch(checkUrl + '?number=' + encodeURIComponent(value), {
                    cache: 'no-store', signal: AbortSignal.timeout(5000)
                });
                if (response.ok) current.available = (await response.json()).available;
            } catch {
                // The server also checks uniqueness inside the registration transaction.
            }
            if (lookup !== current) return;
            current.pending = false;
            validate();
        }

        function validate() {
            const selected = file.files[0];
            const totals = breakdown(amount.value);
            find('[data-net]').value = totals ? money(totals.net) : '';
            find('[data-vat]').value = totals ? money(totals.vat) : '';
            errors.clear();
            if (!number.value)
                errors.set(number, 'Въведете номера на фактурата.');
            else if (!validNumber(number.value))
                errors.set(number, 'Въведете 10-цифрения номер от оригинала с водещите нули.');
            else if (lookup?.available === false)
                errors.set(number, '№' + number.value + ' вече е използван за фактура или известие на фирмата.');
            if (!date.value)
                errors.set(date, 'Въведете датата на фактурата от оригинала.');
            else if (date.value < date.min || date.value > date.max)
                errors.set(date, 'Сверете датата от оригинала. Допустимият период е от ' +
                    date.min.split('-').reverse().join('.') + ' до ' + date.max.split('-').reverse().join('.') + ' г.');
            if (!amount.value)
                errors.set(amount, 'Въведете общата сума с ДДС.');
            else if (totals?.amount !== expected || !expected)
                errors.set(amount, 'Сумата трябва да съвпада с цялото плащане №' + form.dataset.payment + ' от ' + money(expected) + ' €.');
            if (selected && (!fileType(selected) || !selected.size || selected.size > 5 * 1024 * 1024))
                errors.set(file, 'Изберете PDF, JPEG, PNG или WebP до 5 MB.');
            for (const input of [number, date, amount, file]) {
                input.setCustomValidity(errors.get(input) || '');
                input.setAttribute('aria-invalid', String(errors.has(input) || (input === file && !selected)));
            }
            const valid = !errors.size && !lookup?.pending;
            status.classList.toggle('bad', errors.size > 0);
            let message = !number.value && !date.value
                ? 'Въведете номера и датата на фактурата.'
                : errors.values().next().value;
            if (!message && lookup?.pending) message = 'Проверка на номера…';
            if (!message && Number(number.value) > Number(form.dataset.counter)) {
                const next = Number(number.value) + 1;
                message = number.value === '9999999999'
                    ? 'При запис ще се изчерпи номерацията на фактурите и известията.'
                    : 'При запис номерацията на фактурите и известията ще продължи от №' + String(next).padStart(10, '0') + '.';
            }
            if (!message && lookup && lookup.available !== true) message = 'Номерът ще бъде проверен при запис.';
            status.textContent = message || (valid ? 'Сумата съвпада с плащане №' + form.dataset.payment + '.' : '');
            confirm.closest('label').hidden = !selected || errors.has(file);
            confirm.disabled = !selected || !valid;
            submit.disabled = confirm.disabled || !confirm.checked;
            return !submit.disabled;
        }

        function changed() {
            confirm.checked = false;
            validate();
        }
        function clearPreview() {
            if (url) URL.revokeObjectURL(url);
            url = null;
            preview.removeAttribute('href');
            preview.hidden = true;
        }
        function refreshFile() {
            clearPreview();
            changed();
            const selected = file.files[0];
            caption.textContent = selected ? selected.name : originalLabel;
            remove.hidden = !selected;
            attachment.classList.toggle('attached', !!selected && !errors.has(file));
            if (selected && !errors.has(file) && typeof URL.createObjectURL === 'function') {
                url = URL.createObjectURL(new Blob([selected], { type: fileType(selected) }));
                preview.href = url;
                preview.hidden = false;
            }
        }

        number.addEventListener('input', () => {
            if (previousError) previousError.hidden = true;
            checkNumber();
            changed();
        });
        for (const input of [date, amount]) {
            input.addEventListener('input', changed);
            input.addEventListener('change', changed);
        }
        file.addEventListener('change', refreshFile);
        confirm.addEventListener('change', validate);
        remove.addEventListener('click', () => {
            file.value = '';
            refreshFile();
            file.focus();
        });
        form.addEventListener('submit', event => { if (!validate()) event.preventDefault(); });
        window.addEventListener('pagehide', clearPreview);
        window.addEventListener('pageshow', event => {
            if (event.persisted) {
                checkNumber();
                refreshFile();
            }
        });
        checkNumber();
        refreshFile();
        attachment.classList.add('enhanced');
        file.classList.add('visually-hidden');
    }

    if (typeof module !== 'undefined') module.exports = { breakdown, bind };
    if (typeof document !== 'undefined') {
        const form = document.querySelector('[data-external-advance]');
        if (form) bind(form);
    }
})();
