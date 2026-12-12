(function () {
    'use strict';
    const choices = document.getElementById('checkout-choices');
    if (!choices) return;
    const method = document.getElementById('delivery-method');
    const unavailable = document.getElementById('delivery-unavailable');
    const modes = Array.from(choices.querySelectorAll('input[type="radio"]'));
    const courier = document.getElementById('checkout-courier');
    const provider = document.getElementById('checkout-provider');
    const kind = document.getElementById('checkout-destination-kind');
    const destinations = kind ? Array.from(kind.querySelectorAll('input[type="radio"]')) : [];
    const city = document.getElementById('delivery-city');
    const office = document.getElementById('delivery-office');
    const officeLabel = document.getElementById('delivery-office-label');
    const postal = document.getElementById('PostalCode');
    const address = document.getElementById('Address');
    const extra = document.getElementById('AddressDetails');

    // The form posts a single DeliveryMethod. Restore only options still offered for this cart.
    const initial = method.value;
    const initialCarrier = provider && Array.from(provider.options).find(option =>
        option.value && (option.value === initial || option.dataset.address === initial));
    // Staff can change the cart in place. If that removed a method, require an explicit new choice.
    const selected = modes.find(r => r.value === (initialCarrier ? 'courier' : initial)) || (unavailable ? null : modes[0]);
    modes.forEach(radio => radio.checked = radio === selected);
    if (initialCarrier) {
        provider.value = initialCarrier.value;
        const destination = initialCarrier.value === initial ? 'office' : 'address';
        destinations.forEach(radio => radio.checked = radio.value === destination);
    }
    function update(notify) {
        const mode = modes.find(radio => radio.checked);
        if (unavailable) unavailable.hidden = !!mode;
        const byCourier = mode?.value === 'courier';
        const carrier = byCourier && provider.selectedOptions[0];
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
        city.disabled = !toOffice && !toAddress;
        city.required = !city.disabled;
        office.disabled = !toOffice;
        office.required = toOffice;
        address.disabled = postal.disabled = extra.disabled = !toAddress;
        address.required = toAddress;
        if (notify || previous !== method.value) method.dispatchEvent(new Event('change', { bubbles: true }));
    }

    modes.concat(destinations).forEach(radio => radio.addEventListener('change', () => update(true)));
    provider?.addEventListener('change', () => {
        city.value = '';
        update(true);
    });
    update(false);
    window.addEventListener('pageshow', () => update(false));
}());
