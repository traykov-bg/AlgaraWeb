(() => {
    'use strict';
    function initialize(root) {
        const form = root.querySelector('[data-visit-editor]');
        if (!form) return;
        const team = form.querySelector('[data-team]');
        const people = form.querySelectorAll('[data-person]');
        const confirmed = form.querySelector('[data-confirmed]');
        const agreement = form.querySelector('[data-agreement]');
        const fields = form.querySelector('[data-confirmed-fields]');
        const updateFields = () => { fields.hidden = !confirmed.checked; };

        team.addEventListener('change', () => {
            const members = new Set((team.selectedOptions[0]?.dataset.members || '').split(','));
            people.forEach(person => { person.checked = members.has(person.value); });
        });
        form.addEventListener('input', event => {
            if (event.target !== agreement && event.target.name !== 'Form.OverrideReason') agreement.checked = false;
        });
        confirmed.addEventListener('change', updateFields);
        updateFields();
    }

    initialize(document);
    document.addEventListener('admin:editor', event => initialize(event.detail.root));
})();
