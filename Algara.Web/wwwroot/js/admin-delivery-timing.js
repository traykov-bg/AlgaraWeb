(() => {
    'use strict';
    const iso = date => date.toISOString().slice(0, 10);
    const parse = day => {
        if (!/^\d{4}-\d{2}-\d{2}$/.test(day) || day < '0001-01-01') return null;
        const date = new Date(day + 'T00:00:00Z');
        return Number.isFinite(date.getTime()) && iso(date) === day ? date : null;
    };
    const split = value => value.split(/[,\r\n]/).map(s => s.trim()).filter(Boolean);
    function preview(base, standard, override, travel, saturday, days) {
        const date = parse(base);
        if (!date || base > '9998-12-31' || !Number.isInteger(standard) || standard < 1 || standard > 180 ||
            !Number.isInteger(override) || override < 1 || override > 180 ||
            !Number.isInteger(travel) || travel < 0 || travel > 60 || days.some(d => !parse(d))) return null;
        const holidays = new Set(days);
        const total = Math.max(standard, override) + travel;
        let chair, table;
        for (let count = 0; count < total;) {
            date.setUTCDate(date.getUTCDate() + 1);
            if (date.getUTCFullYear() > 9999) return null;
            const weekday = date.getUTCDay();
            if (!weekday || (weekday === 6 && !saturday) || holidays.has(iso(date))) continue;
            count++;
            if (count === standard) table = iso(date);
            if (count === override) chair = iso(date);
        }
        return { total, chair, table, estimate: iso(date) };
    }

    if (typeof module !== 'undefined') module.exports = { preview };
    if (typeof document === 'undefined') return;
    const byId = id => document.getElementById(id);
    const form = byId('timing-form'), panel = byId('timing-preview');
    const raw = byId('ClosedDates'), calendar = byId('timing-calendar'), entry = byId('timing-new');
    const list = byId('timing-days'), limit = Number(calendar.dataset.limit);
    const dates = () => split(raw.value);
    const formatter = new Intl.DateTimeFormat('bg-BG', { day: 'numeric', month: 'long', year: 'numeric', timeZone: 'UTC' });
    const format = day => formatter.format(parse(day));
    const duration = n => n === 1 ? '1 работен ден' : n + ' работни дни';
    function update() {
        const base = byId('timing-base'), custom = byId('timing-chair'), method = byId('timing-method').value;
        const standard = byId('ManufacturingDays').valueAsNumber, travel = byId(method).valueAsNumber;
        const result = custom.validity.valid && byId(method).validity.valid &&
            preview(base.value, standard, custom.value ? custom.valueAsNumber : standard, travel, byId('Saturday').checked, dates());
        byId('timing-invalid').hidden = !!result;
        byId('timing-valid').hidden = !result;
        if (!result) return;
        const pickup = method === 'PickupDays';
        byId('timing-title').textContent = pickup ? 'Готовност за вземане' : 'Очаквана доставка';
        byId('timing-estimate').textContent = 'до ' + format(result.estimate);
        byId('timing-total').textContent = duration(result.total) + ' след потвърждението';
        byId('timing-chair-day').textContent = 'до ' + format(result.chair);
        byId('timing-table-day').textContent = 'до ' + format(result.table);
        byId('timing-leg').textContent = pickup ? 'Подготовка' : 'Доставка';
        byId('timing-travel').textContent = travel === 0 ? 'При готовност' : duration(travel);
    }

    function showDays() {
        const values = dates();
        const invalid = values.length > limit || values.some(d => !parse(d)) || values.length !== new Set(values).size;
        byId('timing-raw').hidden = !invalid;
        calendar.hidden = invalid;
        if (invalid) return;
        list.replaceChildren();
        for (const day of values) {
            const button = document.createElement('button');
            button.type = 'button';
            button.textContent = format(day) + ' ×';
            button.setAttribute('aria-label', 'Премахни ' + format(day));
            button.addEventListener('click', () => {
                raw.value = dates().filter(d => d !== day).join(',');
                byId('timing-error').textContent = '';
                showDays();
                update();
                entry.focus({ preventScroll: true });
            });
            list.append(button);
        }
    }

    function addDate() {
        const values = dates();
        const error = !parse(entry.value) ? 'Изберете дата.' :
            values.includes(entry.value) ? 'Тази дата вече е добавена.' :
            values.length >= limit ? 'Може да въведете до ' + limit + ' почивни дни.' : '';
        byId('timing-error').textContent = error;
        if (error) { entry.focus(); return false; }
        values.push(entry.value);
        raw.value = values.sort().join(',');
        entry.value = '';
        showDays();
        update();
        return true;
    }
    byId('timing-add').addEventListener('click', addDate);
    entry.addEventListener('keydown', event => {
        if (event.key === 'Enter') { event.preventDefault(); addDate(); }
    });
    entry.addEventListener('input', () => { byId('timing-error').textContent = ''; });
    form.addEventListener('submit', event => {
        if (!calendar.hidden && entry.value && !addDate()) event.preventDefault();
    }, true);
    for (const target of [form, panel]) {
        target.addEventListener('input', update);
        target.addEventListener('change', update);
    }
    window.addEventListener('pageshow', () => { showDays(); update(); });
    panel.hidden = false;
    showDays();
    update();
})();
