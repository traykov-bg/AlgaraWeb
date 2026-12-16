(function initProduct(event) {
    'use strict';
    if (!event) document.addEventListener?.('admin:editor', initProduct);

    function initialise(editor) {
        const list = editor.querySelector('[data-parcel-list]');
        const template = editor.querySelector('[data-parcel-template]');
        const useCatalog = editor.querySelector('[data-shipping-use-catalog]');
        const courier = editor.querySelector('[data-shipping-courier]');
        const add = editor.querySelector('[data-parcel-add]');
        const maximum = Number(editor.dataset.maxParcels);
        const status = editor.querySelector('[data-parcel-status]');
        const rows = () => Array.from(list.querySelectorAll('[data-parcel-row]'));

        function refresh() {
            const current = rows();
            const reuse = useCatalog.checked && current.length === 1;
            current.forEach((row, index) => {
                row.querySelector('[data-parcel-title]').textContent = 'Колет ' + (index + 1);
                row.querySelector('[data-parcel-remove]').setAttribute('aria-label', 'Премахни колет ' + (index + 1));
                row.querySelectorAll('[data-parcel-field]').forEach(input => {
                    const field = input.dataset.parcelField;
                    input.name = 'ShippingParcels[' + index + '].' + field;
                    input.id = 'ShippingParcels_' + index + '__' + field;
                    const invariant = row.querySelector('[data-parcel-invariant="' + field + '"]');
                    invariant.value = input.name;
                    invariant.disabled = false;
                    row.querySelector('[data-parcel-label="' + field + '"]').htmlFor = input.id;
                    const error = row.querySelector('[data-parcel-error="' + field + '"]');
                    if (error) error.setAttribute('data-valmsg-for', input.name);
                });
                row.querySelectorAll('[data-parcel-dimension]').forEach(input => {
                    input.disabled = reuse;
                    input.required = !reuse;
                    row.querySelector('[data-parcel-invariant="' + input.dataset.parcelField + '"]').disabled = reuse;
                });
                row.querySelector('[data-parcel-catalog-note]').hidden = !reuse;
                const copy = row.querySelector('[data-parcel-copy]');
                if (copy) copy.hidden = reuse;
            });
            add.disabled = current.length >= maximum;
            editor.querySelector('[data-parcel-empty]').hidden = current.length > 0;
            status.textContent = useCatalog.checked && !reuse
                ? 'Потвърждението за каталогови размери изисква точно един колет.'
                : current.length + ' / ' + maximum + ' колета за една бройка.';
        }

        function addParcel() {
            if (rows().length >= maximum) return;
            const row = template.content.firstElementChild.cloneNode(true);
            list.appendChild(row);
            refresh();
            row.querySelector('[data-parcel-field]').focus();
        }
        add.addEventListener('click', addParcel);
        courier?.addEventListener('change', () => { if (courier.checked && !rows().length) addParcel(); });
        list.addEventListener('click', event => {
            const copy = event.target.closest('[data-parcel-copy]');
            if (copy && list.contains(copy)) {
                const row = copy.closest('[data-parcel-row]');
                const fields = Array.from(row.querySelectorAll('[data-parcel-dimension]'));
                const values = fields.map(field => copy.form.elements[field.dataset.parcelField].value);
                if (!values.every(value => Number(value) > 0)) {
                    status.textContent = 'Попълнете и трите размера в „Основни данни“.';
                    return;
                }
                fields.forEach((field, index) => { field.value = values[index]; });
                status.textContent = 'Размерите са копирани в избрания колет.';
                return;
            }
            const button = event.target.closest('[data-parcel-remove]');
            if (!button || !list.contains(button)) return;
            button.closest('[data-parcel-row]').remove();
            refresh();
            add.focus();
        });
        useCatalog.addEventListener('change', refresh);
        refresh();
    }

    document.querySelectorAll('[data-product-shipping]').forEach(initialise);
})();
