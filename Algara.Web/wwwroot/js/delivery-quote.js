(function () {
    'use strict';
    const staff = document.getElementById('staff-order-form');
    const form = document.getElementById('delivery-quote-form') || (staff?.hasAttribute('data-store-staff') && staff);
    if (!form) return;
    const method = document.getElementById('delivery-method');
    const city = document.getElementById('delivery-city');
    const office = document.getElementById('delivery-office');
    const result = document.getElementById('delivery-quote-result');
    const cities = document.getElementById('delivery-cities');
    const status = document.getElementById('delivery-city-status');
    const picker = document.getElementById('delivery-city-picker');
    const toggle = document.getElementById('delivery-city-toggle');
    const popup = document.getElementById('delivery-city-popup');
    const empty = document.getElementById('delivery-city-empty');
    const officeStatus = document.getElementById('delivery-office-status');
    const officeRetry = document.getElementById('delivery-office-retry');
    let savedOffice = staff && office.dataset.savedOffice;
    let officeVersion = 0;
    let names = null;
    let filtered = [];
    let activeIndex = -1;
    let query = '';
    let requestVersion = 0;
    function lookupBody(fields) {
        const token = form.querySelector('input[name="__RequestVerificationToken"]').value;
        const body = new URLSearchParams({ __RequestVerificationToken: token, method: method.value, ...fields });
        if (staff) {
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
    function isOffice() {
        // Checkout supplies the explicit kind. The standalone quote page still uses a method select.
        return method.dataset?.destination ? method.dataset.destination === 'office'
            : method.value === '2' || method.value === '4';
    }
    function validateCity() {
        if (!cities) return;
        // A staff preview or a manual lookup can already supply the verified office list.
        const valid = (names && names.includes(city.value)) || (staff && office.options.length > 1);
        city.setCustomValidity(isOffice() && !valid ? status.dataset.select : '');
        if (names && isOffice()) status.textContent = valid && (office.value || office.options.length > 1) ? '' : status.dataset.select;
    }
    function closeCities() {
        popup.hidden = true;
        city.setAttribute('aria-expanded', 'false');
        toggle.setAttribute('aria-expanded', 'false');
        city.removeAttribute('aria-activedescendant');
        activeIndex = -1;
    }
    function selectCity(name) {
        city.value = name;
        clearOffice();
        clearQuote();
        validateCity();
        closeCities();
        loadOffices();
        if (form.dataset.quoteUrl || staff) form.dispatchEvent(new Event('delivery-invalidated'));
    }
    async function loadOffices() {
        const version = officeVersion;
        const restore = savedOffice;
        savedOffice = null;
        allowRetry(false);
        officeStatus.textContent = officeStatus.dataset.loading;
        office.setAttribute('aria-busy', 'true');
        try {
            const response = await fetch(form.dataset.officesUrl, {
                method: 'POST', credentials: 'same-origin',
                body: lookupBody({ city: city.value, json: 'true' })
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
            validateCity();
        } catch {
            if (version === officeVersion) officeStatus.textContent = officeStatus.dataset.error;
        } finally {
            if (version === officeVersion) {
                office.removeAttribute('aria-busy');
                allowRetry(office.options.length === 1);
            }
        }
    }
    function renderCities() {
        filtered = (names || []).filter(name => name.toLocaleLowerCase().includes(query.trim().toLocaleLowerCase()));
        activeIndex = -1;
        city.removeAttribute('aria-activedescendant');
        cities.replaceChildren(...filtered.map((name, index) => {
            const option = document.createElement('div');
            option.id = 'delivery-city-option-' + index;
            option.className = 'delivery-city-option';
            option.setAttribute('role', 'option');
            option.setAttribute('aria-selected', 'false');
            option.textContent = name;
            // Keep focus on the editable combobox while choosing with a mouse.
            option.addEventListener('mousedown', event => event.preventDefault());
            option.addEventListener('click', () => selectCity(name));
            return option;
        }));
        empty.hidden = names === null || filtered.length !== 0;
    }
    function openCities() {
        if (!isOffice()) return;
        query = city.value;
        renderCities();
        popup.hidden = false;
        city.setAttribute('aria-expanded', 'true');
        toggle.setAttribute('aria-expanded', 'true');
    }
    function moveActive(step) {
        if (!filtered.length) return;
        activeIndex = activeIndex < 0 ? (step > 0 ? 0 : filtered.length - 1)
            : (activeIndex + step + filtered.length) % filtered.length;
        Array.from(cities.children).forEach((option, index) => option.setAttribute('aria-selected', String(index === activeIndex)));
        const option = cities.children[activeIndex];
        city.setAttribute('aria-activedescendant', option.id);
        option.scrollIntoView({ block: 'nearest' });
    }
    async function loadCities() {
        if (!cities) return;
        allowRetry(false);
        const enabled = isOffice();
        const version = ++requestVersion;
        const officesAtStart = officeVersion;
        names = null;
        closeCities();
        cities.replaceChildren();
        empty.hidden = true;
        status.hidden = !enabled;
        toggle.hidden = !enabled;
        city.setAttribute('autocomplete', enabled ? 'off' : 'address-level2');
        if (enabled) {
            city.setAttribute('role', 'combobox');
            city.setAttribute('aria-autocomplete', 'list');
            city.setAttribute('aria-controls', cities.id);
        } else {
            ['role', 'aria-autocomplete', 'aria-controls', 'aria-expanded'].forEach(attribute => city.removeAttribute(attribute));
        }
        city.removeAttribute('aria-busy');
        validateCity();
        if (!enabled) return;
        status.textContent = status.dataset.loading;
        city.setAttribute('aria-busy', 'true');
        try {
            const response = await fetch(form.dataset.citiesUrl, { method: 'POST', credentials: 'same-origin', body: lookupBody() });
            if (!response.ok) throw new Error('lookup');
            const values = await response.json();
            if (!Array.isArray(values) || values.some(x => typeof x !== 'string')) throw new Error('format');
            if (version !== requestVersion) return;
            names = values;
            allowRetry(!names.length && office.options.length === 1);
            renderCities();
            // Keep a valid prefilled city usable when switching from an address to an office.
            if ((form.dataset.quoteUrl || staff) && officeVersion === officesAtStart && office.options.length === 1 &&
                names.includes(city.value)) loadOffices();
        } catch {
            if (version === requestVersion) {
                status.textContent = staff && office.options.length > 1 ? '' : status.dataset.error;
                allowRetry(office.options.length === 1);
            }
        }
        finally {
            if (version === requestVersion) {
                city.removeAttribute('aria-busy');
                validateCity();
            }
        }
    }
    function clearQuote() { if (result) result.hidden = true; }
    function clearOffice() {
        ++officeVersion;
        savedOffice = null;
        allowRetry(isOffice() && !names?.length);
        if (officeStatus) {
            officeStatus.textContent = '';
            office.removeAttribute('aria-busy');
            office.setCustomValidity(isOffice() ? officeStatus.dataset.select : '');
        }
        if (office) { office.value = ''; while (office.options.length > 1) office.remove(1); }
    }
    function display() {
        const value = Number(method.value);
        const toOffice = isOffice();
        const visibility = {
            'destination': value !== 0, 'address': value !== 0 && !toOffice,
            'office': toOffice, 'own': value === 1, 'courier': value >= 2, 'pickup': method.value === '0'
        };
        Object.keys(visibility).forEach(key => {
            form.querySelectorAll('[data-delivery-' + key + ']').forEach(element => { element.hidden = !visibility[key]; });
        });
    }
    form.addEventListener('input', clearQuote);
    form.addEventListener('change', clearQuote);
    method.addEventListener('change', function () { clearOffice(); display(); });
    city.addEventListener('input', clearOffice);
    if (officeStatus) office.addEventListener('change', () => {
        const prompt = isOffice() && !office.value ? officeStatus.dataset.select : '';
        office.setCustomValidity(prompt);
        officeStatus.textContent = prompt;
    });
    if (cities) {
        city.addEventListener('focus', () => openCities());
        city.addEventListener('click', () => { if (popup.hidden) openCities(); });
        city.addEventListener('input', function () { validateCity(); openCities(); });
        city.addEventListener('keydown', function (event) {
            if (!isOffice() || event.isComposing) return;
            if (event.key === 'ArrowDown' || event.key === 'ArrowUp') {
                event.preventDefault();
                if (popup.hidden) openCities();
                moveActive(event.key === 'ArrowDown' ? 1 : -1);
            } else if (event.key === 'Enter' && !popup.hidden) {
                event.preventDefault();
                if (activeIndex >= 0) selectCity(filtered[activeIndex]);
                else if (filtered.length === 1) selectCity(filtered[0]);
            } else if (event.key === 'Escape' && !popup.hidden) {
                event.preventDefault();
                closeCities();
            } else if (event.key === 'Tab') closeCities();
        });
        toggle.addEventListener('mousedown', event => event.preventDefault());
        toggle.addEventListener('click', function () {
            const wasOpen = !popup.hidden;
            city.focus();
            if (wasOpen) closeCities(); else openCities();
        });
        picker.addEventListener('focusout', event => {
            if (!picker.contains(event.relatedTarget)) closeCities();
        });
        document.addEventListener('pointerdown', event => {
            if (!picker.contains(event.target)) closeCities();
        });
        method.addEventListener('change', loadCities);
        loadCities();
    }
    display();
}());
