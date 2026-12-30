(function () {
    'use strict';
    const choices = document.getElementById('checkout-choices');
    if (!choices) return;
    const method = document.getElementById('delivery-method');
    const unavailable = document.getElementById('delivery-unavailable');
    const modes = Array.from(choices.querySelectorAll('input[type="radio"]'));
    const courier = document.getElementById('checkout-courier');
    const provider = document.getElementById('checkout-provider');
    const testNotice = document.getElementById('econt-test-notice');
    const kind = document.getElementById('checkout-destination-kind');
    const destinations = kind ? Array.from(kind.querySelectorAll('input[type="radio"]')) : [];
    const city = document.getElementById('delivery-city');
    const office = document.getElementById('delivery-office');
    const officeLabel = document.getElementById('delivery-office-label');
    const postal = document.getElementById('PostalCode');
    const address = document.getElementById('Address');
    const extra = document.getElementById('AddressDetails');
    const fallback = document.getElementById('delivery-fallback-token');
    const notice = document.getElementById('delivery-fallback-notice');
    const reset = document.getElementById('delivery-fallback-reset');
    const ownChoice = document.getElementById('delivery-own-choice');
    const own = modes.find(radio => radio.value === '1');

    // The form posts a single DeliveryMethod. Restore only options still offered for this cart.
    const initial = method.value;
    const initialCarrier = provider && Array.from(provider.options).find(option =>
        option.value && (option.value === initial || option.dataset.address === initial));
    // Staff can change the cart in place. If that removed a method, require an explicit new choice.
    const staleFallback = fallback && initial === '1' && !fallback.value;
    if (staleFallback) method.dataset.pendingSettlement = 'true';
    const selected = modes.find(r => !r.disabled && r.value === (initialCarrier ? 'courier' : initial))
        || (unavailable || staleFallback ? null : modes[0]);
    modes.forEach(radio => radio.checked = radio === selected);
    if (initialCarrier) {
        provider.value = initialCarrier.value;
        const destination = initialCarrier.value === initial ? 'office' : 'address';
        destinations.forEach(radio => radio.checked = radio.value === destination);
    }
    function showFallback() {
        ownChoice.hidden = own.disabled = !fallback.value;
        fallback.disabled = !fallback.value || method.value !== '1';
        notice.hidden = !fallback.value || !(Number(method.value) >= 2);
        reset.hidden = !method.dataset.pendingSettlement;
    }

    function update(notify) {
        const mode = modes.find(radio => radio.checked && !radio.disabled);
        if (mode) delete method.dataset.pendingSettlement;
        if (unavailable) unavailable.hidden = !!mode || !!method.dataset.pendingSettlement;
        const byCourier = mode?.value === 'courier';
        const carrier = byCourier && provider.selectedOptions[0];
        if (testNotice) testNotice.hidden = !byCourier || carrier.value !== '2';
        const destination = byCourier && destinations.find(radio => radio.checked);
        const toOffice = byCourier && !!carrier.value && destination.value === 'office';
        const toAddress = mode?.value === '1' || (byCourier && !!carrier.value && !toOffice);
        const previous = method.value;
        if (courier) {
            courier.hidden = !byCourier;
            provider.disabled = !byCourier;
            kind.disabled = !byCourier;
        }
        // No provider chosen yet is distinct from store pickup (0).
        if (byCourier && carrier.value) {
            method.value = toOffice ? carrier.value : carrier.dataset.address;
            method.dataset.label = carrier.textContent + ' · ' + destination.dataset.label;
            officeLabel.textContent = officeLabel.dataset.carrierLabel.replace('{0}', carrier.textContent);
        } else {
            method.value = byCourier ? '' : mode?.value ?? '';
            method.dataset.label = mode?.dataset.label ?? '';
        }
        method.dataset.destination = byCourier && carrier.value ? destination.value : '';
        city.disabled = !toOffice && !toAddress && !method.dataset.pendingSettlement;
        city.required = !city.disabled;
        office.disabled = !toOffice;
        office.required = toOffice;
        address.disabled = postal.disabled = extra.disabled = !toAddress;
        address.required = toAddress;
        if (fallback) {
            if ((notify || previous !== method.value) && method.value !== '1') fallback.value = '';
            showFallback();
        }
        if (notify || previous !== method.value) method.dispatchEvent(new Event('change', { bubbles: true }));
    }

    if (fallback) {
        const code = city.form.querySelector('[name$="SettlementCode"]');
        const destinationFields = [address, postal, office];
        let grantedFor = code.value;
        let quoted = destinationFields.map(field => field.value);
        // Only a current courier quote refusal may authorize an alternative.
        method.addEventListener('delivery:courier', event => {
            if (method.value === '1') return;
            fallback.value = Number(method.value) >= 2 && typeof event.detail === 'string' ? event.detail.trim() : '';
            grantedFor = code.value;
            quoted = destinationFields.map(field => field.value);
            showFallback();
        });
        function revoke() {
            if (!fallback.value) return;
            fallback.value = '';
            if (!own.checked) return showFallback();
            own.checked = false;
            // Keep the city editable while a new method is awaiting explicit selection.
            method.dataset.pendingSettlement = 'true';
            update(true);
        }
        function editDestination({ target, type }) {
            if (!fallback.value) return;
            if (target === city && type !== 'change' || target === code && grantedFor !== code.value || target.name?.startsWith('Lines['))
                return revoke();
            // The address blur after a refusal should not swallow the click on our delivery option.
            const index = destinationFields.indexOf(target);
            if (!own.checked && index >= 0 && target.value !== quoted[index]) revoke();
        }
        city.form.addEventListener('input', editDestination, true);
        city.form.addEventListener('change', editDestination, true);
        city.form.addEventListener('submit', event => {
            if (!own.checked || /^(add|remove):/.test(event.submitter?.value)) revoke();
        }, true);
    }
    modes.concat(destinations).forEach(radio => radio.addEventListener('change', () => update(true)));
    // The local settlement is independent of the courier. Refresh only the carrier's offices.
    provider?.addEventListener('change', () => update(true));
    update(false);
    window.addEventListener('pageshow', () => update(false));
}());
