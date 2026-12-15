(function () {
    'use strict';

    const editor = document.querySelector('[data-role-editor]');
    if (!editor) return;

    // The same server-rendered editor works inline if native dialogs are unavailable.
    if (editor.showModal) {
        editor.removeAttribute('open');
        editor.showModal();
        editor.addEventListener('cancel', event => {
            event.preventDefault();
            window.location.replace(editor.querySelector('[data-role-close]').href);
        });
    }

    const search = editor.querySelector('[data-role-search]');
    const noMatches = editor.querySelector('.access-empty');
    const groups = Array.from(editor.querySelectorAll('fieldset'));
    const controls = new Map();
    const requires = new Map();
    const dependents = new Map();
    const titles = new Map();
    const normalize = value => value.trim().replace(/\s+/g, ' ').toLocaleLowerCase('bg');

    for (const group of groups) {
        const name = group.querySelector('legend').textContent;
        for (const label of group.querySelectorAll('label')) {
            const input = label.querySelector('input');
            const needs = input.dataset.requires.split(' ').filter(Boolean);
            controls.set(input.value, input);
            titles.set(input.value, name + ' · ' + label.querySelector('span').firstChild.textContent.trim());
            requires.set(input.value, needs);
            for (const key of needs) {
                if (!dependents.has(key)) dependents.set(key, []);
                dependents.get(key).push(input.value);
            }
        }
    }

    const applySearch = () => {
        const terms = normalize(search.value).split(' ');
        for (const group of groups) {
            let visible = false;
            for (const label of group.querySelectorAll('label')) {
                const key = label.querySelector('input').value;
                const text = normalize(titles.get(key) + ' ' + key);
                label.hidden = !terms.every(term => text.includes(term));
                if (!label.hidden) visible = true;
            }
            group.hidden = !visible;
        }
        noMatches.hidden = !search.value.trim() || groups.some(group => !group.hidden);
    };
    search.addEventListener('input', applySearch);
    search.parentElement.hidden = groups.length === 0;
    (editor.querySelector('.validation-summary-errors') || editor.querySelector('#NewRoleName') ||
        (groups.length ? search : editor.querySelector('[data-role-close]'))).focus({ preventScroll: true });

    const defaults = editor.querySelector('[data-role-defaults]');
    if (!defaults) return;

    const count = editor.querySelector('[data-role-count]');
    const note = editor.querySelector('[data-role-note]');
    const inputs = Array.from(controls.values());

    function refresh(message) {
        const changed = inputs.filter(input => input.checked !== input.defaultChecked).length;
        count.textContent = inputs.filter(input => input.checked).length;
        note.textContent = message || (changed ? 'Промени · ' + changed : 'Няма промени.');
    }

    // Traverse the catalog's direct prerequisites on grant and the reverse graph on revoke.
    editor.addEventListener('change', event => {
        const current = event.target;
        if (controls.get(current.value) !== current || current.disabled) return;
        const graph = current.checked ? requires : dependents;
        const pending = new Set([current.value]);
        const automatic = [];
        for (const key of pending) {
            for (const next of graph.get(key) || []) {
                const input = controls.get(next);
                if (!input || input.disabled || pending.has(next)) continue;
                pending.add(next);
                if (input.checked === current.checked) continue;
                input.checked = current.checked;
                automatic.push(titles.get(next));
            }
        }
        refresh(automatic.length ? (current.checked ? 'Добавени' : 'Изключени') + ' · ' +
            automatic.slice(0, 2).join(', ') + (automatic.length > 2 ? ' и още ' + (automatic.length - 2) : '') : '');
    });

    defaults.addEventListener('click', () => {
        for (const input of inputs) {
            if (!input.disabled) input.checked = input.dataset.default === 'yes';
        }
        search.value = '';
        applySearch();
        refresh('Изборът е обновен. Промените ще влязат в сила след запис.');
    });
    defaults.hidden = false;
    editor.querySelector('[data-role-help]').hidden = false;
})();
