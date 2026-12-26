(() => {
    'use strict';
    const form = document.querySelector('[data-combined]');
    const company = document.querySelector('#ci-company');
    company?.addEventListener('change', () => {
        // A new recipient always starts with an empty selection.
        if (form) form.hidden = true;
        if (company.value) company.form.requestSubmit();
    });
    if (!form) return;
    const find = selector => form.querySelector(selector);
    const rows = [...form.querySelectorAll('[data-ci-row]')].map(element => ({
        element,
        data: element.dataset,
        pick: element.querySelector('[name="receiptNs"]'),
        check: element.querySelector('[name="checkedReceiptNs"]'),
        number: element.querySelector('strong').textContent
    }));
    const filter = find('[data-ci-filter]');
    const method = find('[name="methodN"]');
    const submit = find('[type="submit"]');
    const clear = find('[data-ci-clear]');
    const available = rows.filter(r => !r.pick.disabled);
    const euro = new Intl.NumberFormat('bg-BG', { style: 'currency', currency: 'EUR' });
    const money = cents => euro.format(cents / 100);
    const normalize = value => value.trim().replace(/^[№#]\s*/, '').toLocaleLowerCase('bg');

    function refresh(resetMethod) {
        const term = normalize(filter.value);
        const selected = available.filter(r => r.pick.checked);
        let visible = 0;
        for (const row of rows) {
            row.element.hidden = !normalize(row.data.search).includes(term);
            if (!row.element.hidden) visible++;
            if (row.check) {
                row.check.disabled = !row.pick.checked;
                if (row.check.disabled) row.check.checked = false;
            }
        }
        find('[data-ci-empty]').hidden = visible > 0;
        find('[data-ci-count]').textContent = 'Избрани ' + selected.length + ' от ' + available.length;
        find('[data-ci-selected]').textContent = selected.map(r => r.number).join(' · ');
        clear.disabled = selected.length === 0;
        const methods = new Set(selected.map(r => r.data.method));
        if (resetMethod) method.value = methods.size === 1 ? selected[0].data.method : '';

        // Amounts in integer cents. Round the basis once for the 20% group before deductions.
        const sum = key => selected.reduce((total, r) => total + Number(r.data[key]), 0);
        const sales = sum('sale');
        const advances = sum('advance');
        const net = Math.round(sales * 5 / 6) - sum('advanceNet');
        const total = sales - advances;
        const values = { sales, advances: advances ? -advances : 0, net, vat: total - net,
            total, paid: sum('paid'), due: sum('due') };
        for (const el of form.querySelectorAll('[data-ci-sum]'))
            el.textContent = money(values[el.dataset.ciSum]);

        const pending = selected.find(r => r.check && !r.check.checked);
        let error = '';
        if (selected.length < 2) error = 'Изберете поне две разписки.';
        else if (pending) error = 'Проверете авансовите плащания по ' + pending.number + '.';
        else if (!method.value) error = methods.size > 1
            ? 'Начините на плащане се различават. Изберете един за фактурата.'
            : 'Изберете начин на плащане.';
        else if (net < 0 || total < net) error = 'Проверете приспадането на авансите и ДДС.';
        submit.disabled = !!error;
        find('[data-ci-message]').textContent = error || (total === 0
            ? 'Авансите покриват цялата сума. Нужно е допълнително потвърждение.'
            : 'При прегледа няма да бъде заделен номер.');
    }
    filter.addEventListener('input', () => refresh(false));
    filter.addEventListener('keydown', e => { if (e.key === 'Enter') e.preventDefault(); });
    form.addEventListener('change', e => refresh(e.target.name === 'receiptNs'));
    clear.addEventListener('click', () => {
        for (const row of available) row.pick.checked = false;
        filter.value = '';
        refresh(true);
    });
    refresh(!method.value);
})();
