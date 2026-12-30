(function () {
    'use strict';

    // Both checkout forms use the carrier only for offices, after a local settlement is chosen.
    function bindOffices(form, method, city, code, office) {
        const officeStatus = form.querySelector('#delivery-office-status');
        const officeRetry = form.querySelector('#delivery-office-retry');
        const fallback = form.querySelector('#delivery-fallback-token');
        let savedOffice = office.dataset.savedOffice;
        let officeVersion = 0;
        function isOffice() { return method.dataset.destination === 'office'; }
        function lookupBody(fields) {
            const token = form.querySelector('input[name="__RequestVerificationToken"]').value;
            const body = new URLSearchParams({ __RequestVerificationToken: token, method: method.value, ...fields });
            if (form.hasAttribute('data-store-staff')) {
                // Only product identities and edited quantities are needed, never customer data.
                for (const input of form.querySelectorAll('input[name^="Lines["]')) {
                    if (/^Lines\[\d+\]\.(ProductN|VariantN|Quantity)$/.test(input.name)) body.set(input.name, input.value);
                }
            }
            return body;
        }
        function allowRetry(show) {
            if (officeRetry) officeRetry.disabled = officeRetry.hidden = !show;
        }
        async function loadOffices() {
            if (!isOffice() || !code.value || !city.value || office.options.length > 1) return;
            if (fallback?.value) method.dispatchEvent(new Event('delivery:courier'));
            const version = ++officeVersion;
            const restore = savedOffice;
            savedOffice = null;
            allowRetry(false);
            officeStatus.textContent = officeStatus.dataset.loading;
            office.setAttribute('aria-busy', 'true');
            try {
                const response = await fetch(form.dataset.officesUrl, {
                    method: 'POST', credentials: 'same-origin',
                    body: lookupBody({ city: city.value, settlementCode: code.value, json: 'true' })
                });
                if (!response.ok) throw new Error('lookup');
                const data = await response.json();
                if (version !== officeVersion) return;
                if (data.errorKey) {
                    const messages = JSON.parse(officeStatus.dataset.errors);
                    officeStatus.textContent = Object.hasOwn(messages, data.errorKey) ? messages[data.errorKey] : officeStatus.dataset.error;
                    return;
                }
                if (!Array.isArray(data.offices) || data.offices.some(row => !row ||
                    typeof row.code !== 'string' || typeof row.name !== 'string' || typeof row.address !== 'string')) throw new Error('format');
                for (const row of data.offices) {
                    const option = document.createElement('option');
                    option.value = row.code;
                    option.textContent = row.name + ' — ' + row.address;
                    office.appendChild(option);
                }
                if (restore && data.offices.some(row => row.code === restore)) office.value = restore;
                officeStatus.textContent = office.value ? '' : data.offices.length ? officeStatus.dataset.select : JSON.parse(officeStatus.dataset.errors).NoOffices;
                office.setCustomValidity(office.value ? '' : officeStatus.dataset.select);
            } catch {
                if (version === officeVersion) officeStatus.textContent = officeStatus.dataset.error;
            } finally {
                if (version === officeVersion) {
                    office.removeAttribute('aria-busy');
                    allowRetry(office.options.length === 1);
                }
            }
        }
        function clearOffice() {
            ++officeVersion;
            savedOffice = null;
            allowRetry(false);
            officeStatus.textContent = '';
            office.removeAttribute('aria-busy');
            office.value = '';
            while (office.options.length > 1) office.remove(1);
            office.setCustomValidity(isOffice() ? officeStatus.dataset.select : '');
        }
        function display() {
            const destination = !!method.value && method.value !== '0';
            form.querySelector('[data-delivery-destination]').hidden = !destination && !method.dataset.pendingSettlement;
            form.querySelector('[data-delivery-office]').hidden = !isOffice();
            for (const block of form.querySelectorAll('[data-delivery-address]')) block.hidden = !destination || isOffice();
            loadOffices();
        }
        if (!form.hasAttribute('data-store-staff')) officeRetry?.addEventListener('click', loadOffices);
        office.addEventListener('change', () => {
            const prompt = isOffice() && !office.value ? officeStatus.dataset.select : '';
            office.setCustomValidity(prompt);
            officeStatus.textContent = prompt;
        });
        form.addEventListener('input', event => {
            if (event.target.name?.startsWith('Lines[') && isOffice()) {
                clearOffice();
                allowRetry(!!code.value);
            }
        });
        city.addEventListener('input', clearOffice);
        code.addEventListener('input', () => { clearOffice(); loadOffices(); });
        method.addEventListener('change', () => { clearOffice(); display(); });
        display();
    }

    function bindPicker(picker) {
        const city = picker.querySelector('[role="combobox"]');
        const code = picker.querySelector('input[type="hidden"]');
        const toggle = picker.querySelector('button');
        const popup = picker.querySelector('.delivery-city-popup');
        const list = popup.querySelector('[role="listbox"]');
        const empty = popup.querySelector('p');
        const status = picker.parentElement.querySelector('.delivery-city-status');
        const admin = picker.closest('[data-destination]');
        const method = admin ? admin.querySelector('[data-method]') : city.form.querySelector('#delivery-method');
        const office = admin ? admin.querySelector('[data-office]') : city.form.querySelector('#delivery-office');
        let rows = [], active = -1, timer, version = 0;
        let selectedName = city.value;

        function validate() {
            const required = !city.disabled && !code.value;
            city.setCustomValidity(required ? status.dataset.select : '');
            status.textContent = required ? status.dataset.select : '';
        }
        function close() {
            ++version;
            clearTimeout(timer);
            rows = [];
            active = -1;
            list.replaceChildren();
            popup.hidden = empty.hidden = true;
            city.setAttribute('aria-expanded', 'false');
            toggle?.setAttribute('aria-expanded', 'false');
            city.removeAttribute('aria-activedescendant');
            city.removeAttribute('aria-busy');
            validate();
        }
        function select(row) {
            city.value = selectedName = row.name;
            code.value = row.code;
            close();
            // The chosen name may equal the previous name, while its municipality has changed.
            code.dispatchEvent(new Event('input', { bubbles: true }));
        }
        function render(matches) {
            rows = matches;
            list.replaceChildren(...rows.map((row, index) => {
                const option = document.createElement('div');
                option.id = city.id + '-option-' + index;
                option.className = 'delivery-city-option';
                option.setAttribute('role', 'option');
                option.setAttribute('aria-selected', 'false');
                const name = document.createElement('span');
                const area = document.createElement('small');
                name.textContent = row.type + ' ' + row.name;
                area.textContent = status.dataset.area.replace('{0}', row.municipality).replace('{1}', row.region);
                option.append(name, area);
                option.addEventListener('mousedown', event => event.preventDefault());
                option.addEventListener('click', () => {
                    if (rows[index] === row) select(row);
                });
                return option;
            }));
            empty.hidden = !!rows.length;
            popup.hidden = false;
            city.setAttribute('aria-expanded', 'true');
            toggle?.setAttribute('aria-expanded', 'true');
        }
        async function search(term, current) {
            try {
                const response = await fetch(picker.dataset.settlementsUrl + '?term=' + encodeURIComponent(term),
                    { method: 'GET', credentials: 'same-origin' });
                if (!response.ok) throw new Error('lookup');
                const data = await response.json();
                if (current !== version) return;
                if (!Array.isArray(data) || data.some(row => !row || typeof row.code !== 'string' || !/^\d{5}$/.test(row.code)
                    || ['name', 'type', 'municipality', 'region'].some(key => typeof row[key] !== 'string' || !row[key])))
                    throw new Error('format');
                validate();
                render(data);
            } catch {
                if (current === version) status.textContent = status.dataset.error;
            } finally {
                if (current === version) city.removeAttribute('aria-busy');
            }
        }
        function open(debounce = false) {
            if (city.disabled) return;
            close();
            const current = version;
            const request = () => {
                city.setAttribute('aria-busy', 'true');
                status.textContent = status.dataset.loading;
                search(city.value.trim(), current);
            };
            if (debounce) timer = setTimeout(request, 180);
            else request();
        }
        function changeMethod() {
            const enabled = Number(method.value) > 0 || !!method.dataset.pendingSettlement;
            city.required = enabled;
            city.disabled = code.disabled = !enabled;
            close();
        }
        function clearSelection() {
            selectedName = code.value = '';
        }
        function move(step) {
            if (!rows.length) return;
            active = active < 0 ? (step > 0 ? 0 : rows.length - 1) : (active + step + rows.length) % rows.length;
            Array.from(list.children).forEach((option, index) => option.setAttribute('aria-selected', String(index === active)));
            const choice = list.children[active];
            city.setAttribute('aria-activedescendant', choice.id);
            choice.scrollIntoView({ block: 'nearest' });
        }
        city.addEventListener('focus', () => open());
        city.addEventListener('click', () => { if (popup.hidden && !city.hasAttribute('aria-busy')) open(); });
        city.addEventListener('input', () => { clearSelection(); open(true); });
        city.addEventListener('change', () => {
            if (code.value && selectedName !== city.value) {
                clearSelection();
                close();
                code.dispatchEvent(new Event('input', { bubbles: true }));
            }
        });
        city.addEventListener('keydown', event => {
            if (event.isComposing) return;
            if (event.key === 'ArrowDown' || event.key === 'ArrowUp') {
                event.preventDefault();
                if (popup.hidden && !city.hasAttribute('aria-busy')) open();
                move(event.key === 'ArrowDown' ? 1 : -1);
            } else if (event.key === 'Enter' && (!popup.hidden || !code.value)) {
                event.preventDefault();
                if (active >= 0) select(rows[active]);
                else if (rows.length === 1) select(rows[0]);
            } else if (event.key === 'Escape') {
                event.preventDefault();
                close();
            } else if (event.key === 'Tab') close();
        });
        toggle?.addEventListener('mousedown', event => event.preventDefault());
        toggle?.addEventListener('click', () => {
            const wasOpen = !popup.hidden;
            city.focus();
            if (wasOpen) close();
            else if (!city.hasAttribute('aria-busy')) open();
        });
        picker.addEventListener('focusout', event => {
            if (!picker.contains(event.relatedTarget)) close();
        });
        method.addEventListener('change', changeMethod);
        changeMethod();
        if (admin) {
            const clearOffice = () => office.replaceChildren(new Option(office.dataset.empty, ''));
            city.addEventListener('input', clearOffice);
            code.addEventListener('input', clearOffice);
            const fallback = admin.querySelector('[data-transport-fallback]');
            const notice = admin.querySelector('[data-fallback-notice]');
            if (fallback?.value) {
                const original = code.value;
                function update() {
                    fallback.disabled = !fallback.value || method.value !== '1';
                    if (notice) notice.hidden = !fallback.value || Number(method.value) < 2;
                }
                function revoke() {
                    fallback.value = '';
                    update();
                }
                update();
                method.addEventListener('change', () => method.value === '1' ? update() : revoke());
                for (const type of ['input', 'change']) {
                    admin.addEventListener(type, event => {
                        if (method.value !== '1' && (event.target === office || /\.(Address|PostalCode)$/.test(event.target.name))) revoke();
                    });
                }
                city.form.addEventListener('submit', () => { if (method.value !== '1') revoke(); }, true);
                city.addEventListener('input', revoke);
                code.addEventListener('input', () => { if (code.value !== original) revoke(); });
                city.form.addEventListener('input', event => {
                    if (/^(Lines|Quantities|Specifications)\[/.test(event.target.name)) revoke();
                });
                city.form.addEventListener('click', event => {
                    if (event.target.closest('[data-remove], [data-product-results] button, [value^="add:"], [value^="remove:"]')) revoke();
                }, true);
            }
        } else bindOffices(city.form, method, city, code, office);
    }

    const init = root => root.querySelectorAll('[data-settlements-url]').forEach(bindPicker);
    init(document);
    document.addEventListener('admin:editor', event => init(event.detail.root));
}());
