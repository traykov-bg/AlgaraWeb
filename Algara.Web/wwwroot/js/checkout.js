(function () {
    'use strict';
    const byId = id => document.getElementById(id);
    const form = byId('delivery-quote-form');
    if (!form || !form.dataset.quoteUrl) return;

    // MVC adds a second hidden input for each checkbox. Use the actual control.
    const field = name => form.querySelector('[name="' + name + '"]');
    const value = name => field(name).disabled ? '' : field(name).value.trim();
    const method = field('Method');
    const token = field('QuoteToken');
    const terms = field('TermsAccepted');
    const review = byId('checkout-review');
    const next = byId('checkout-review-button');
    const submit = byId('checkout-submit');
    const status = byId('quote-status');
    const retry = byId('quote-retry');
    const deliveryFields = ['Method', 'City', 'PostalCode', 'Address', 'OfficeCode'];
    const editButtons = document.querySelectorAll('[data-edit-checkout]');
    let version = 0, timer, request, submitting = false;
    const euro = amount => amount + ' €';

    function lineView(line) {
        const row = document.createElement('div');
        row.className = 'order-mini-row';
        if (line.image) {
            const image = document.createElement('img');
            image.src = line.image;
            image.alt = '';
            row.append(image);
        }
        const description = document.createElement('div');
        function append(parent, tag, content) {
            const node = document.createElement(tag);
            node.textContent = content;
            parent.append(node);
        }
        append(description, 'strong', line.name);
        if (line.variant) append(description, 'small', line.variant);
        append(description, 'small', line.quantity + ' × ' + euro(line.price));
        append(description, 'small', line.availability);
        row.append(description);
        append(row, 'strong', euro(line.total));
        return row;
    }

    function showQuote(data) {
        byId('checkout-lines').replaceChildren(...data.lines.map(lineView));
        byId('quote-count').textContent = data.itemCount;
        byId('quote-before').textContent = data.beforeDiscount;
        byId('quote-goods').textContent = data.goods;
        const discount = byId('quote-discount');
        discount.textContent = data.discount || '';
        discount.closest('.order-saving').hidden = !data.discount;
        const shipping = byId('quote-delivery');
        shipping.textContent = data.freeDelivery ? shipping.dataset.free : euro(data.delivery);
        byId('quote-total').textContent = euro(data.total);
        byId('quote-address').textContent = data.address;
        byId('quote-google').hidden = !data.google;
        byId('payment-note').textContent = data.paymentNotice;
        const badge = document.querySelector('.algara-cart-btn .badge');
        if (badge) badge.textContent = data.itemCount;
    }

    function schedule() {
        ++version;
        clearTimeout(timer);
        request?.abort();
        if (!review.hidden) edit();
        token.value = '';
        next.disabled = submit.disabled = true;
        retry.hidden = true;
        field('Address').required = method.value === '1' || method.dataset.destination === 'address';
        byId('quote-delivery').textContent = byId('quote-total').textContent = '—';
        byId('quote-address').textContent = '';
        byId('quote-google').hidden = true;
        const payment = byId('payment-note');
        payment.textContent = payment.dataset.default;
        status.textContent = '';
        timer = setTimeout(calculate, 700);
    }

    async function calculate() {
        const current = version;
        const office = method.dataset.destination === 'office';
        if (!method.value || (method.value !== '0' && (!value('City') ||
            (office ? !value('OfficeCode') : method.value !== '1' && !value('Address'))))) return;
        // Only the quote inputs are sent here. Contacts and optional account details stay in the form.
        const body = new URLSearchParams();
        for (const name of [...deliveryFields, 'SubmissionToken', '__RequestVerificationToken']) {
            body.set(name, value(name));
        }
        status.textContent = form.dataset.loading;
        request = new AbortController();
        try {
            const response = await fetch(form.dataset.quoteUrl, {
                method: 'POST', credentials: 'same-origin', body, signal: request.signal
            });
            if (!response.ok) throw new Error('quote');
            const data = await response.json();
            if (current !== version) return;
            if (data.error) {
                status.textContent = data.error;
                retry.hidden = false;
                return;
            }
            if (!data.token || typeof data.token !== 'string' || !Array.isArray(data.lines) || !data.lines.length)
                throw new Error('quote');
            showQuote(data);
            token.value = data.token;
            status.textContent = '';
            next.disabled = submitting;
        } catch (error) {
            if (current === version && error.name !== 'AbortError') {
                status.textContent = form.dataset.failed;
                retry.hidden = false;
            }
        }
    }

    function optional(checkbox, panel, names) {
        const check = field(checkbox);
        if (!check) return;
        const update = () => {
            byId(panel).hidden = !check.checked;
            for (const name of names) {
                const input = field(name);
                input.disabled = !check.checked;
                input.required = check.checked;
                if (!check.checked) {
                    input.value = '';
                    input.setCustomValidity('');
                }
            }
        };
        check.addEventListener('change', update);
        update();
    }

    function reviewAddress() {
        if (method.value === '0') return method.dataset.pickupAddress;
        if (method.dataset.destination === 'office') {
            const office = byId('quote-address').textContent || field('OfficeCode').selectedOptions[0].textContent;
            return value('City') + ' · ' + office;
        }
        return ['City', 'PostalCode', 'Address', 'AddressDetails'].map(value).filter(Boolean).join(', ');
    }

    function displayReview() {
        byId('review-name').textContent = value('FirstName') + ' ' + value('LastName');
        byId('review-email').textContent = value('Email');
        byId('review-phone').textContent = value('Phone');
        byId('review-method').textContent = method.dataset.label;
        byId('review-address').textContent = reviewAddress();
        if (byId('review-site')) {
            byId('review-site').textContent = byId('checkout-site-name')?.textContent ||
                field('SiteN').selectedOptions[0].textContent;
        }
        byId('review-registration').hidden = !field('CreateAccount')?.checked;
        for (const [section, input] of [['Note', 'Comment'], ['Invoice', 'InvoiceDetails']]) {
            const container = byId('review-' + section);
            const content = value(input);
            container.hidden = !content;
            container.querySelector('p').textContent = content;
        }
    }

    function setStep(reviewing, focusSection) {
        if (!reviewing) terms.checked = false;
        terms.disabled = !reviewing;
        submit.disabled = !reviewing || !token.value || submitting;
        next.hidden = byId('checkout-editor').hidden = reviewing;
        const staffOrder = byId('staff-checkout');
        if (staffOrder) staffOrder.hidden = reviewing;
        review.hidden = byId('checkout-confirm').hidden = !reviewing;
        const heading = byId('order-heading');
        heading.textContent = reviewing ? heading.dataset.reviewTitle : heading.dataset.editTitle;
        const delivery = byId('order-delivery-step');
        const final = byId('order-review-step');
        delivery.hidden = reviewing;
        document.querySelector('.order-track [data-edit-checkout]').hidden = !reviewing;
        (reviewing ? delivery : final).removeAttribute('aria-current');
        (reviewing ? final : delivery).setAttribute('aria-current', 'step');
        const section = focusSection && byId(focusSection);
        if (section) {
            section.scrollIntoView({ block: 'start' });
            const first = section.querySelector('input[type=radio]:checked') ||
                section.querySelector('input:not([type=hidden]), textarea');
            first?.focus({ preventScroll: true });
        } else {
            heading.focus({ preventScroll: true });
            window.scrollTo(0, 0);
        }
    }

    function edit(section) {
        setStep(false, section);
        if (window.location.hash === '#review') {
            window.history.replaceState(window.history.state, '', window.location.pathname + window.location.search);
        }
    }

    function preview() {
        if (next.disabled || submitting || !token.value) return;
        if (field('CreateAccount')?.checked) {
            const confirm = field('ConfirmPassword');
            confirm.setCustomValidity(field('Password').value === confirm.value ? '' : form.dataset.badPassword);
        }
        if (!form.reportValidity()) return;
        displayReview();
        setStep(true);
        // Reuse the review entry after edits so repeated changes do not fill the Back history.
        if (window.history.state?.checkoutReview) window.history.replaceState(window.history.state, '', '#review');
        else window.history.pushState({ checkoutReview: true }, '', '#review');
    }

    optional('CreateAccount', 'account-fields', ['Password', 'ConfirmPassword']);
    optional('InvoiceRequested', 'invoice-fields', ['InvoiceDetails']);
    next.addEventListener('click', preview);
    retry.addEventListener('click', schedule);
    editButtons.forEach(button => button.addEventListener('click', () => edit(button.dataset.editCheckout)));
    for (const event of ['input', 'change']) {
        form.addEventListener(event, e => {
            const name = e.target.name;
            if (deliveryFields.includes(name)) schedule();
            else if (!review.hidden && e.target !== terms) edit();
            if (name === 'Password' || name === 'ConfirmPassword') field('ConfirmPassword').setCustomValidity('');
        });
    }
    form.addEventListener('delivery-invalidated', schedule);
    form.addEventListener('submit', e => {
        if (submitting || review.hidden || e.submitter !== submit || !terms.checked || !token.value) {
            e.preventDefault();
            return;
        }
        submitting = true;
        submit.disabled = true;
    });
    window.addEventListener('popstate', () => {
        if (!review.hidden) setStep(false);
        else if (window.location.hash === '#review') edit();
    });
    window.addEventListener('pageshow', event => {
        if (!event.persisted) return;
        submitting = false;
        schedule();
    });
    if (window.location.hash === '#review') edit();
    schedule();
}());
