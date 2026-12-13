(function () {
    'use strict';

    // All three panels remain readable until the switcher is ready.
    const modes = document.querySelector('.ixShip .ixModes');
    if (!modes) return;
    const options = Array.from(modes.querySelectorAll('button[aria-controls]'), button => ({
        button,
        panel: document.getElementById(button.getAttribute('aria-controls'))
    }));
    if (!options.length || options.some(option => !option.panel)) return;

    function select(selected) {
        for (const option of options) {
            option.button.setAttribute('aria-pressed', String(option === selected));
            option.panel.hidden = option !== selected;
        }
        for (const field of document.querySelectorAll('.algara-language-selector input[name="returnUrl"]')) {
            const url = new URL(field.value, location.origin);
            if (selected === options[0]) url.searchParams.delete('method');
            else url.searchParams.set('method', selected.panel.id);
            field.value = url.pathname + url.search;
        }
    }

    for (const option of options) {
        option.button.addEventListener('click', () => select(option));
    }
    const method = new URLSearchParams(location.search).get('method');
    select(options.find(option => option.panel.id === method) || options[0]);
    modes.hidden = false;
})();
