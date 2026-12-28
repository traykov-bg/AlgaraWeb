(() => {
    'use strict';

    function evaluate({ qty, reserved, value, cost = '', canPrice, invalid, duplicate, excluded }) {
        const error = (text, needsCost = false) => ({ state: 'error', text, needsCost });
        if (excluded) return { state: 'skip', text: 'Изключен' };
        if (invalid) return error(invalid);
        if (duplicate) return error('Кодът се повтаря. Оставете един ред с общото количество.');
        const raw = value.trim();
        if (!raw) return { state: 'skip', text: 'Пропуснат' };
        const count = Number(raw);
        if (!/^\d+$/.test(raw) || count > 1000000) return error('Въведете цяло число от 0 до 1 000 000.');
        if (count < reserved) return error('Запазени са ' + reserved + ' бр. Проверете броя или резервациите.');
        const needsCost = !qty && count > 0;
        if (needsCost || count > qty && cost.trim()) {
            if (!canPrice) return error('Нова наличност може да се заведе от служител с право за складова себестойност.');
            const price = cost.trim().replace(',', '.');
            if (!/^\d{1,6}(\.\d{1,6})?$/.test(price) || Number(price) < .01 || Number(price) > 999999.99)
                return error('Въведете себестойност от 0,01 до 999 999,99 € без ДДС.', true);
        }
        const difference = count - qty;
        return difference === 0 ? { state: 'same', text: 'Без промяна' }
            : { state: 'diff', text: (difference > 0 ? '+' : '') + difference, difference, needsCost };
    }

    if (typeof module !== 'undefined') module.exports = { evaluate };
    if (typeof document === 'undefined') return;
    const root = document.querySelector('[data-inventory-excel]');
    if (!root) return;
    function catalogPicker(picker) {
        const input = picker.querySelector('#ix-find');
        const options = picker.querySelector('#ix-options');
        const status = picker.querySelector('[role=status]');
        let controller, timer;
        const close = () => {
            clearTimeout(timer);
            controller?.abort();
            options.hidden = true;
            options.replaceChildren();
            status.textContent = '';
        };
        async function lookup(query) {
            const request = new AbortController();
            controller = request;
            try {
                const url = new URL(picker.dataset.ixCatalog, document.baseURI);
                url.searchParams.set('q', query);
                const res = await fetch(url, { signal: request.signal });
                if (!res.ok) throw new Error();
                const data = await res.json();
                if (request.signal.aborted) return;
                status.textContent = data.length ? 'Намерени позиции · ' + data.length : 'Няма намерени артикули.';
                for (const item of data) {
                    const button = document.createElement('button');
                    button.type = 'submit';
                    button.setAttribute('form', 'ix-counts');
                    button.formAction = picker.dataset.add;
                    button.name = 'selection';
                    button.value = item.productN + ':' + (item.variantN || 0);
                    const title = document.createElement('strong');
                    title.textContent = item.name;
                    const stock = document.createElement('small');
                    stock.textContent = item.sku + ' · По система ' + item.quantity + ' · Запазени ' + item.reserved;
                    button.append(title, stock);
                    options.append(button);
                }
                options.hidden = !data.length;
            } catch {
                if (!request.signal.aborted) status.textContent = 'Търсенето е недостъпно. Опитайте отново.';
            }
        }
        input.addEventListener('input', () => {
            close();
            const query = input.value.trim();
            if (!query) return;
            status.textContent = 'Търсене…';
            timer = setTimeout(() => lookup(query), 240);
        });
        picker.addEventListener('keydown', event => {
            if (event.key === 'Escape') { close(); input.focus(); }
            if (event.key === 'ArrowDown' || event.key === 'ArrowUp') {
                event.preventDefault();
                const buttons = Array.from(options.children);
                const i = buttons.indexOf(event.target);
                if (event.key === 'ArrowDown') buttons[i + 1]?.focus();
                else (buttons[i - 1] || input).focus();
            }
        });
        document.addEventListener('click', event => { if (!picker.contains(event.target)) close(); });
    }

    const picker = root.querySelector('[data-ix-catalog]');
    if (picker) catalogPicker(picker);
    const toggle = root.querySelector('[data-ix-toggle]');
    if (toggle) {
        const panel = root.querySelector('#ix-excel');
        toggle.hidden = false;
        panel.hidden = toggle.getAttribute('aria-expanded') !== 'true';
        toggle.addEventListener('click', () => {
            panel.hidden = !panel.hidden;
            toggle.setAttribute('aria-expanded', String(!panel.hidden));
        });
    }
    const store = root.querySelector('#ix-store');
    if (store) {
        store.form.querySelector('button').hidden = true;
        store.addEventListener('change', () => {
            if (root.querySelector('[data-row]') && !window.confirm('Смяната на склада ще изчисти текущото преброяване. Да продължа ли?')) {
                store.value = store.dataset.selected;
                return;
            }
            store.form.requestSubmit();
        });
    }
    const upload = root.querySelector('[data-ix-upload]');
    if (upload) {
        const button = upload.querySelector('button');
        const input = upload.querySelector('input[type=file]');
        const choose = () => {
            const file = input.files[0];
            const valid = file && /\.xlsx$/i.test(file.name) && file.size && file.size <= 8388608;
            root.querySelector('[data-ix-file]').textContent = !file ? 'Пуснете Excel файла тук' :
                valid ? file.name : 'Изберете Excel файл .xlsx до 8 MB.';
            root.querySelector('[data-ix-pick]').textContent = file ? 'Смени файла' : 'Избери файл';
            button.hidden = !valid;
        };
        input.addEventListener('change', choose);
        choose();
    }
    const form = root.querySelector('[data-ix-mode]');
    if (!form) return;
    if (form.dataset.ixMode === 'confirm') {
        const save = form.querySelector('[data-ix-save]');
        const update = () => {
            save.disabled = form.elements.confirmedStoreN?.checked === false ||
                !form.elements.agreement.checked || !form.elements.reason.value.trim();
        };
        form.addEventListener('input', update);
        window.addEventListener('pageshow', update);
        form.addEventListener('submit', () => { save.disabled = true; });
        update();
        return;
    }
    const rows = Array.from(form.querySelectorAll('[data-row]'), el => ({
        el, sku: el.dataset.sku, qty: Number(el.dataset.qty), reserved: Number(el.dataset.reserved),
        input: el.querySelector('.ix-input'), delta: el.querySelector('.ix-delta'),
        free: el.querySelector('[data-ix-free]'), cost: el.querySelector('.ix-cost'),
        price: el.querySelector('.ix-cost input'), issue: el.querySelector('.ix-issue'),
        message: el.querySelector('.ix-issue span'), exclude: el.querySelector('.ix-issue input')
    }));
    if (!rows.length) return;
    const search = form.querySelector('[data-ix-search]');
    for (const row of rows) row.terms = row.el.querySelector('.ix-name').textContent.toLowerCase();
    search.addEventListener('input', show);
    const filters = form.querySelectorAll('[data-filter]');
    const next = form.querySelector('.ix-base button');
    let filter = 'all';
    function show() {
        const term = search.value.trim().toLowerCase();
        let visible = 0;
        for (const row of rows) {
            // Keep the active editor while the user is still typing inside this row.
            const hidden = filter !== 'all' && filter !== row.state || term && !row.terms.includes(term);
            row.el.hidden = !!hidden && !row.el.contains(document.activeElement);
            if (!row.el.hidden) visible++;
        }
        form.querySelector('[data-ix-empty]').hidden = visible > 0;
        filters.forEach(button => button.setAttribute('aria-pressed', String(button.dataset.filter === filter)));
    }

    function paint(row, result) {
        const { state, difference, text, needsCost } = result;
        const error = state === 'error';
        const excluded = !!row.exclude?.checked;
        row.state = row.el.dataset.state = state;
        row.input.readOnly = excluded;
        row.input.setAttribute('aria-invalid', String(error && !needsCost));
        row.issue.hidden = !error && !excluded;
        row.message.textContent = row.el.dataset.label + ' · ' + text;
        row.delta.dataset.sign = !difference ? '' : difference > 0 ? 'plus' : 'minus';
        row.delta.textContent = error ? 'Проверете' : text;
        row.free.textContent = error || excluded ? '—' :
            (row.qty - row.reserved) + (difference ? ' → ' + (row.qty + difference - row.reserved) : '');
        if (row.cost) {
            const keepPrice = error && row.exclude && row.price.value.trim();
            row.price.disabled = row.cost.hidden = !needsCost && !(difference > 0) && !keepPrice;
            row.price.setAttribute('aria-invalid', String(error && !!needsCost));
        }
    }

    function update(event) {
        const totals = { all: rows.length, diff: 0, same: 0, skip: 0, error: 0, plus: 0, minus: 0 };
        const frequencies = new Map();
        for (const row of rows) {
            if (!row.exclude?.checked) frequencies.set(row.sku, (frequencies.get(row.sku) || 0) + 1);
        }
        const edited = event?.target?.closest?.('[data-row]');
        for (const row of rows) {
            if (!edited || row.sku === edited.dataset.sku) {
                const result = evaluate({
                    ...row, value: row.input.value, cost: row.price?.value, canPrice: form.dataset.price === 'yes',
                    excluded: row.exclude?.checked, invalid: row.el.dataset.invalid, duplicate: frequencies.get(row.sku) > 1
                });
                row.difference = result.difference || 0;
                paint(row, result);
            }
            totals[row.state]++;
            totals[row.difference > 0 ? 'plus' : 'minus'] += row.difference;
        }
        form.querySelectorAll('[data-total]').forEach(label => {
            const key = label.dataset.total;
            label.textContent = (key === 'plus' ? '+' : '') + totals[key];
        });
        form.querySelector('[data-ix-warning]').hidden = !totals.error;
        form.querySelector('[data-ix-diff]').textContent = totals.diff + (totals.diff === 1 ? ' разлика' : ' разлики');
        next.disabled = !!totals.error || totals.diff + totals.same === 0;
        next.textContent = totals.diff || totals.error ? 'Преглед преди запис →' :
            totals.same ? 'Приключи без документ' : 'Въведете преброени бройки';
        show();
    }
    filters.forEach(button => button.addEventListener('click', () => { filter = button.dataset.filter; show(); }));
    const problems = form.querySelector('[data-ix-problems]');
    problems.hidden = form.querySelector('.ix-filters').hidden = false;
    problems.addEventListener('click', () => {
        search.value = '';
        filter = 'error';
        show();
        rows.find(row => row.state === 'error')?.input.focus();
    });
    form.addEventListener('input', update);
    form.addEventListener('focusin', show);
    window.addEventListener('pageshow', () => update());
    update();
})();
