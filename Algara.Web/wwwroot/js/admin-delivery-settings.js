(() => {
    'use strict';
    const root = document.getElementById('delivery-places');
    if (!root) return;

    const field = root.querySelector('[data-settings-field]');
    const toggle = root.querySelector('#free-add');
    const picker = root.querySelector('#free-picker');
    const region = root.querySelector('#free-region');
    const municipality = root.querySelector('#free-municipality');
    const query = root.querySelector('#free-query');
    const dropdown = root.querySelector('#free-dropdown');
    const menu = root.querySelector('#free-menu');
    const all = root.querySelector('#free-all');
    const results = root.querySelector('#free-results');
    const status = root.querySelector('#free-status');
    const apply = root.querySelector('#free-apply');
    const reset = root.querySelector('#free-reset');
    const list = root.querySelector('.delivery-list');
    const rows = root.querySelector('#free-places');
    const codes = () => Array.from(rows.children, row => row.dataset.code);
    const hint = status.textContent;
    // Keep the draft across filters. Only the explicit Add action changes the posted field.
    const pending = new Map();
    const visible = new Map();
    let timer, request;

    function sync(message) {
        const selected = codes().sort();
        field.value = selected.join(',');
        list.hidden = selected.length === 0;
        root.querySelector('#free-empty').hidden = !list.hidden;
        root.querySelector('#free-count').textContent = selected.length;
        root.querySelector('#free-feedback').textContent = message;
    }

    function updateSelection() {
        let checked = 0;
        for (const [code, { box }] of visible) {
            box.checked = pending.has(code);
            if (box.checked) checked++;
        }
        all.disabled = visible.size === 0;
        all.checked = !all.disabled && checked === visible.size;
        all.indeterminate = checked > 0 && !all.checked;
        root.querySelector('#free-visible').textContent = '(' + visible.size + ')';
        root.querySelector('#free-selected').textContent = pending.size;
        const outside = pending.size - checked;
        root.querySelector('#free-outside').textContent = outside ? ' (' + outside + ' извън филтъра)' : '';
        apply.disabled = reset.hidden = pending.size === 0;
        toggle.textContent = picker.hidden ? 'Добави' : pending.size ? 'Отказ' : 'Затвори';
    }

    function expand(open) {
        menu.hidden = !open;
        dropdown.setAttribute('aria-expanded', String(open));
    }

    function clearResults() {
        clearTimeout(timer);
        request?.abort();
        results.replaceChildren();
        visible.clear();
        expand(false);
        updateSelection();
    }

    function setMunicipalities(names) {
        municipality.replaceChildren(new Option('Всички общини', ''));
        for (const name of names) municipality.append(new Option(name, name));
        municipality.disabled = !names.length;
    }

    function showPicker(open) {
        picker.hidden = !open;
        toggle.setAttribute('aria-expanded', String(open));
        pending.clear();
        clearResults();
        region.value = query.value = '';
        setMunicipalities([]);
        status.textContent = hint;
        (open ? region : toggle).focus();
    }

    function placeRow(place) {
        const row = document.createElement('tr');
        row.dataset.code = place.code;
        const name = document.createElement('th');
        name.scope = 'row';
        name.textContent = place.type + ' ' + place.name;
        row.append(name);
        row.insertCell().textContent = place.municipality;
        row.insertCell().textContent = place.region;
        const remove = document.createElement('button');
        remove.type = 'button';
        remove.className = 'btn';
        remove.setAttribute('aria-label', 'Премахни ' + name.textContent + ', ' + context(place));
        const icon = document.createElement('i');
        icon.className = 'bi bi-trash';
        icon.setAttribute('aria-hidden', 'true');
        remove.append(icon);
        row.insertCell().append(remove);
        return row;
    }

    function context(place) {
        return 'общ. ' + place.municipality + ', обл. ' + place.region;
    }

    function render(places) {
        const saved = new Set(codes());
        for (const place of places) {
            if (saved.has(place.code) || visible.has(place.code)) continue;
            const label = document.createElement('label');
            label.className = 'free-check';
            const box = document.createElement('input');
            box.type = 'checkbox';
            box.value = place.code;
            box.dataset.settingsSearch = '';
            const title = document.createElement('span');
            title.textContent = place.type + ' ' + place.name;
            const detail = document.createElement('small');
            detail.textContent = context(place);
            title.append(detail);
            label.append(box, title);
            results.append(label);
            visible.set(place.code, { place, box });
            box.addEventListener('change', () => {
                if (box.checked) pending.set(place.code, place);
                else pending.delete(place.code);
                updateSelection();
            });
        }
        updateSelection();
        expand(visible.size > 0);
        status.textContent = visible.size ? '' : places.length ? 'Всички намерени места вече са добавени.' : 'Няма намерени населени места.';
    }

    async function search(term) {
        request = new AbortController();
        const { signal } = request;
        status.textContent = 'Търсене…';
        try {
            const params = new URLSearchParams({ region: region.value, municipality: municipality.value, term });
            const response = await fetch(query.dataset.url + '?' + params, { signal });
            if (!response.ok) throw new Error();
            const data = await response.json();
            if (signal.aborted) return;
            if (municipality.disabled && region.value) setMunicipalities(data.municipalities);
            if (!municipality.value && term.length < 2)
                status.textContent = 'Изберете община или въведете поне два знака.';
            else render(data.places);
        } catch {
            if (!signal.aborted) status.textContent = 'Неуспешно търсене. Опитайте отново.';
        }
    }

    function refresh(delay = false) {
        clearResults();
        const term = query.value.trim();
        if (!municipality.value && term.length < 2 && !(region.value && municipality.disabled)) {
            status.textContent = term ? 'Въведете поне два знака.' : hint;
            return;
        }
        if (delay) timer = setTimeout(() => search(term), 200);
        else search(term);
    }

    rows.addEventListener('click', event => {
        const button = event.target.closest('button');
        if (!button) return;
        const row = button.closest('tr');
        const next = row.nextElementSibling || row.previousElementSibling;
        row.remove();
        sync('Премахнато е ' + row.firstElementChild.textContent);
        if (!picker.hidden) refresh();
        (next?.querySelector('button') || toggle).focus();
    });
    toggle.hidden = false;
    toggle.addEventListener('click', () => showPicker(picker.hidden));
    region.addEventListener('change', () => {
        setMunicipalities([]);
        query.value = '';
        refresh();
    });
    municipality.addEventListener('change', () => {
        query.value = '';
        refresh();
    });
    query.addEventListener('input', () => refresh(true));
    dropdown.addEventListener('click', () => {
        if (visible.size) expand(menu.hidden);
        else {
            refresh();
            query.focus();
        }
    });
    all.addEventListener('change', () => {
        for (const [code, { place }] of visible) {
            if (all.checked) pending.set(code, place);
            else pending.delete(code);
        }
        updateSelection();
    });
    reset.addEventListener('click', () => {
        pending.clear();
        updateSelection();
        query.focus();
    });
    apply.addEventListener('click', () => {
        if (!pending.size) return;
        const saved = new Set(codes());
        const added = Array.from(pending.values()).filter(place => !saved.has(place.code));
        rows.prepend(...added.map(placeRow));
        sync('Добавени населени места · ' + added.length);
        list.scrollTop = 0;
        showPicker(false);
    });
    field.form.addEventListener('submit', event => {
        if (pending.size) {
            event.preventDefault();
            status.textContent = 'Първо добавете маркираните места или изчистете избора.';
            apply.focus();
        }
    }, true);
    picker.addEventListener('keydown', event => {
        if (event.key === 'Escape') {
            event.preventDefault();
            if (menu.hidden) showPicker(false);
            else { expand(false); query.focus(); }
        } else if (event.target === query && event.key === 'ArrowDown' && visible.size) {
            event.preventDefault();
            expand(true);
            all.focus();
        }
    });
})();
