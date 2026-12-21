(() => {
    'use strict';

    function companySearch(form) {
        const field = form.querySelector('#company-search');
        const id = form.querySelector('[data-company-id]');
        const status = form.querySelector('[data-company-status]');
        const results = form.querySelector('#company-results');
        const save = form.querySelector('button[type="submit"]');
        const text = form.dataset;
        let timer, pending;

        function close() {
            clearTimeout(timer);
            pending?.abort();
            results.replaceChildren();
            results.hidden = true;
            status.textContent = '';
        }

        function option(row) {
            const button = document.createElement('button');
            button.type = 'button';
            button.className = 'list-group-item list-group-item-action';
            button.textContent = [row.name, row.eik && text.eik + ' ' + row.eik, text.code + ' ' + row.code]
                .filter(Boolean).join(' · ');
            button.addEventListener('click', () => {
                close();
                id.value = row.n;
                field.value = row.name;
                status.textContent = text.selected + ' · ' + button.textContent;
                save.disabled = false;
                save.focus();
            });
            return button;
        }

        async function lookup(term) {
            pending = new AbortController();
            const { signal } = pending;
            try {
                const response = await fetch(text.searchUrl + '?q=' + encodeURIComponent(term), {
                    signal, headers: { Accept: 'application/json' }
                });
                if (!response.ok) throw new Error();
                const rows = await response.json();
                if (signal.aborted || term !== field.value.trim()) return;
                results.replaceChildren(...rows.map(option));
                results.hidden = rows.length === 0;
                status.textContent = rows.length ? text.count + ' · ' + rows.length : text.empty;
            } catch {
                if (!signal.aborted) status.textContent = text.error;
            }
        }

        field.addEventListener('input', () => {
            close();
            id.value = '';
            save.disabled = true;
            const term = field.value.trim();
            if (term.length >= 2 && term.length <= 100) timer = setTimeout(() => lookup(term), 220);
        });
        form.addEventListener('keydown', event => {
            const { target, key } = event;
            if (target !== field && !results.contains(target)) return;
            if (key === 'Escape' && !results.hidden) {
                event.preventDefault();
                close();
                field.focus();
            } else if (!results.hidden && (key === 'ArrowUp' || key === 'ArrowDown')) {
                event.preventDefault();
                const down = key === 'ArrowDown';
                const next = target === field
                    ? (down ? results.firstElementChild : results.lastElementChild)
                    : (down ? target.nextElementSibling : target.previousElementSibling);
                (next ?? field).focus();
            }
        });
        if (form.querySelector('.field-validation-error')) field.focus();
    }

    function initialNumber(form) {
        const series = form.querySelector('select');
        const number = form.querySelector('input[inputmode="numeric"]');
        const preview = form.querySelector('#number-preview');
        function update() {
            number.setCustomValidity('');
            preview.textContent = '';
            if (!series.value || !number.value) return;
            const issued = series.value === '1';
            const limit = issued ? 9999999999n : 9223372036854775807n;
            // Use exact integers, including series numbers beyond Number.MAX_SAFE_INTEGER.
            const last = /^[0-9]{1,19}$/.test(number.value) ? BigInt(number.value) : 0n;
            if (last < 1n || last > limit) {
                number.setCustomValidity(form.dataset.invalid);
                preview.textContent = form.dataset.invalid;
                return;
            }
            preview.textContent = last === limit ? form.dataset.end :
                form.dataset.next + ' ' + String(last + 1n).padStart(issued ? 10 : 1, '0');
        }
        series.addEventListener('change', update);
        number.addEventListener('input', update);
        update();
    }

    function init(kind) {
        if (kind === 'company') {
            const company = document.querySelector('[data-own-company]');
            if (company) companySearch(company);
        }
        if (kind === 'company' || kind === 'invoice') {
            const initial = document.querySelector('[data-initial-invoice]');
            if (initial) initialNumber(initial);
        }
    }
    init('company');
    document.addEventListener('admin:registers-updated', event => init(event.detail));
    document.querySelector('[data-register-errors] .field-validation-error')?.parentElement.focus();
})();
