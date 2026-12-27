(() => {
    'use strict';
    const editor = document.querySelector('[data-cancellation-picker]');
    if (!editor) return;

    const field = name => editor.elements['Input.' + name];
    const query = selector => editor.querySelector(selector);
    const original = query('[data-cancel-name]');
    const replacement = query('[data-cancel-replace]');
    const buyer = query('[data-customer-query]');
    const message = query('[data-cancel-message]');
    const submit = query('button[type=submit]');
    const balance = query('[data-cancel-balance]');
    const dataProblem = query('[data-cancel-problem]')?.dataset.cancelProblem;
    const operatorProblem = query('[data-operator-problem]')?.dataset.operatorProblem;
    const shortcut = query('[data-cancel-switch]');
    const explanation = field('Reason');
    const suggestion = 'Операторска грешка';
    let suggested = field('Kind').value === 'operator' && explanation.value === suggestion;
    let edited = !!explanation.value && !suggested;
    const choices = editor.querySelectorAll('[data-cancel-kind]');
    const links = editor.querySelectorAll('[data-cancel-link]');

    function refresh() {
        const kind = field('Kind').value;
        const duplicate = kind === 'duplicate';
        const cancelOnly = kind === 'operator';
        const retained = field('RetainedN')?.value;
        const entered = field('Journal').value;
        for (const section of choices) {
            section.hidden = section.dataset.cancelKind !== kind;
            if (section.tagName === 'FIELDSET') section.disabled = section.hidden;
        }
        for (const link of links) link.hidden = link.dataset.cancelLink !== retained;
        const reason = query('[data-cancel-reason]');
        reason.hidden = reason.disabled = kind === 'amount';
        if (shortcut) shortcut.hidden = kind !== 'amount' && kind !== 'data';
        if (replacement) replacement.hidden = duplicate || cancelOnly || kind === 'amount';
        query('[data-cancel-kept]').hidden = !duplicate;
        if (balance) balance.hidden = duplicate || balance.dataset.cancelBalance === 'duplicate' ||
            (cancelOnly && balance.dataset.standalone === 'yes' && !operatorProblem);
        if (original) original.textContent = kind === 'client' && field('RecipientN')?.value ? buyer.value : '';

        let missing = '';
        if (kind === 'amount') missing = 'При промяна на стойността се издава известие. За погрешно издадена фактура изберете „Операторска грешка“.';
        else if (kind === 'data' && dataProblem) missing = dataProblem;
        else if (cancelOnly && operatorProblem) missing = operatorProblem;
        else if (cancelOnly && entered === 'yes') missing = 'Фактурата вече е отразена в ДДС дневник. Анулирането без замяна е недостъпно. Уточнете корекцията със счетоводството.';
        else if (cancelOnly && entered === 'unknown') missing = 'Анулирането без замяна изисква проверка на двата ДДС дневника. Изберете „Не“ само ако никоя страна не е вписала фактурата.';
        else if (entered === 'unknown') missing = 'Уточнете с двете страни вписването в ДДС дневник.';
        else if (duplicate && entered === 'yes') missing = 'Дубликатът е отразен в дневник. Проверете случая със счетоводството.';
        else if (kind === 'client' && !field('RecipientN')?.value) missing = 'Изберете правилния получател от „Контрагенти“.';
        else if (kind === 'text' && (!field('Grounds').value.trim() ||
            field('Grounds').value.trim() === field('Grounds').dataset.original?.trim()))
            missing = 'Въведете поправеното основание на известието.';
        else if (duplicate && (!retained || !field('Verified').checked)) missing = 'Изберете и потвърдете фактурата, която остава в сила.';
        else if (!explanation.value.trim()) missing = 'Запишете конкретната причина за анулиране.';
        else if (cancelOnly && entered !== 'no') missing = 'Проверете дали фактурата фигурира в ДДС дневник на някоя от страните.';
        else if (!entered) missing = 'Проверете дали документът фигурира в ДДС дневник.';
        message.textContent = missing || (entered === 'yes' ? 'Прегледът ще включва протокол за двете страни.' : '');
        message.hidden = !message.textContent;
        submit.disabled = !!missing;
    }

    function selectKind() {
        if (field('Verified')) field('Verified').checked = false;
        if (field('Kind').value === 'operator') {
            if (!edited && !explanation.value) {
                explanation.value = suggestion;
                suggested = true;
            }
        } else if (suggested) {
            explanation.value = '';
            suggested = false;
        }
    }
    function onEdit(event) {
        if (event.target === explanation) {
            edited = true;
            suggested = false;
        }
    }
    query('[data-cancel-operator]')?.addEventListener('click', () => {
        field('Kind').value = 'operator';
        selectKind();
        refresh();
        explanation.focus();
        if (suggested) explanation.select();
    });
    editor.addEventListener('input', event => { onEdit(event); refresh(); });
    editor.addEventListener('change', event => {
        onEdit(event);
        if (event.target === field('Kind')) selectKind();
        if (event.target === field('RetainedN') && field('Verified')) field('Verified').checked = false;
        refresh();
    });
    editor.addEventListener('submit', event => {
        refresh();
        if (submit.disabled) event.preventDefault();
        else submit.disabled = true;
    });

    const review = document.querySelector('[data-cancel-preview]');
    document.querySelector('[data-cancel-edit]')?.addEventListener('click', () => {
        review.remove();
        document.querySelector('[data-cancel-title]').textContent = replacement ? 'Анулиране и замяна' : 'Анулиране';
        editor.hidden = false;
        field('Kind').focus({ preventScroll: true });
        refresh();
        window.scrollTo(0, 0);
    });

    const confirmation = document.querySelector('[data-cancel-confirm]');
    if (confirmation) {
        const checks = Array.from(confirmation.querySelectorAll('input[type=checkbox]'));
        const button = confirmation.querySelector('button[type=submit]');
        const update = () => { button.disabled = !checks.every(check => check.checked); };
        confirmation.addEventListener('change', update);
        confirmation.addEventListener('submit', event => {
            if (button.disabled) event.preventDefault();
            else button.disabled = true;
        });
        window.addEventListener('pageshow', () => {
            for (const check of checks) check.checked = false;
            update();
        });
        update();
    }
    window.addEventListener('pageshow', refresh);
    if (!replacement && field('Kind').value === 'operator') selectKind();
    refresh();
})();
