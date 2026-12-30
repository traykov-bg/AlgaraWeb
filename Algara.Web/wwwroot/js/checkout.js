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
    const fallback = field('TransportFallbackToken');
    const terms = field('TermsAccepted');
    const review = byId('checkout-review');
    const next = byId('checkout-review-button');
    const submit = byId('checkout-submit');
    const status = byId('quote-status');
    const retry = byId('quote-retry');
    const payment = field('Payment');
    // Keep the goods-only restriction between quotes. A fee or carrier refusal belongs to one destination.
    let cartPolicy = payment.dataset.cashRestricted === 'true'
        ? cashLimitPolicy(payment.dataset.bankAvailable === 'true', payment.dataset.storePosAvailable === 'true') : undefined;

    function cashLimitPolicy(bankAvailable, storePosAvailable) {
        return { cashRestricted: true, receiptAvailable: false, bankAvailable, storePosAvailable };
    }

    function storePos(plan) {
        return method.value === '0' && plan?.cashRestricted === true && plan.storePosAvailable === true;
    }

    function bankSelected() {
        return payment.value === 'BankTransfer' || payment.value === 'BankSplit';
    }

    function cashAvailable(plan) {
        return !plan?.cashRestricted && plan?.receiptAvailable !== false;
    }

    const quoteFields = ['Method', 'City', 'SettlementCode', 'PostalCode', 'Address', 'OfficeCode', 'Payment'];
    if (field('SiteN')) quoteFields.push('SiteN');
    const editButtons = document.querySelectorAll('[data-edit-checkout]');
    let version = 0, timer, request, submitting = false;
    let splitAvailable = false;
    const euro = amount => amount + ' €';

    function paymentBlocked(plan) {
        // Card at the store can cover a balance, never a required advance payment.
        return !plan.bankAvailable && (!!plan.deposit || !storePos(plan) && !cashAvailable(plan));
    }

    function showPaymentOptions(plan, total) {
        const kind = method.value === '0' ? 'pickup' : method.value === '1' ? 'own' : 'courier';
        const deposit = plan?.deposit;
        const fullDeposit = !!deposit && !plan.rest;
        splitAvailable = !!deposit && !!plan.rest;
        const bank = bankSelected();
        const pos = storePos(plan);
        const title = byId('payment-title');
        title.textContent = splitAvailable ? title.dataset.balance : title.dataset.normal;
        byId('payment-choices').hidden = fullDeposit;
        const receipt = byId('pay-receipt');
        receipt.value = pos ? 'StorePos' : 'OnReceipt';
        receipt.disabled = !pos && !cashAvailable(plan);
        receipt.checked = !receipt.disabled && payment.value === receipt.value;
        byId('pay-bank').checked = bank;
        byId('pay-bank').disabled = plan?.bankAvailable === false;
        for (const id of ['pay-receipt-label', 'pay-receipt-when', 'pay-bank-when']) {
            const label = byId(id);
            if (id === 'pay-receipt-label' && pos) label.textContent = label.dataset.pos;
            else label.textContent = id === 'pay-bank-when' && !splitAvailable ? label.dataset.advance : label.dataset[kind];
        }
        byId('payment-deposit').hidden = !deposit && !plan?.exempt;
        const heading = byId('payment-deposit-label');
        const detail = byId('payment-deposit-help');
        heading.textContent = deposit
            ? heading.dataset.deposit.replace('{0}', plan.percent).replace('{1}', euro(deposit))
            : heading.dataset.exempt;
        const reason = byId('payment-deposit-reason');
        reason.textContent = !deposit ? '' : kind === 'own' ? reason.dataset.own : reason.dataset.made;
        detail.textContent = !deposit ? '' :
            plan.bankAvailable && payment.value === 'BankTransfer' ? detail.dataset.full : detail.dataset.standard;
        const timing = byId('payment-timing');
        timing.disabled = timing.hidden = !bank || !splitAvailable || !plan.bankAvailable;
        byId('pay-full').checked = payment.value === 'BankTransfer';
        byId('pay-split').checked = payment.value === 'BankSplit';
        byId('pay-split-amount').textContent = deposit ? euro(deposit) : '';
        byId('pay-full-amount').textContent = total ? euro(total) : '';
        const help = byId('payment-help');
        const messages = [];
        if (pos && !fullDeposit) {
            messages.push(help.dataset.pos);
            if (!plan.bankAvailable && deposit) messages.push(help.dataset.unavailable);
        } else if (plan?.cashRestricted) {
            messages.push(!plan.bankAvailable ? help.dataset.limitNoBank :
                bank ? help.dataset.cashRestricted : help.dataset.chooseBank);
        }
        else if (plan && !plan.bankAvailable) messages.push(plan.receiptAvailable ? help.dataset.unavailable : help.dataset.none);
        else if (plan && !plan.receiptAvailable && !fullDeposit) messages.push(help.dataset.receipt);
        if (plan?.bankAvailable && (deposit || bank)) messages.push(help.dataset.transfer);
        byId('payment-contact').hidden = !plan?.cashRestricted || !paymentBlocked(plan);
        help.hidden = !messages.length;
        help.textContent = messages.join(' ');
        if (plan && paymentBlocked(plan)) help.setAttribute('role', 'alert');
        else help.removeAttribute('role');
    }

    function showCashLimit(data) {
        // Keep the chosen delivery. Only the customer may request a bank transfer quote.
        if (fallback && Number(method.value) >= 2) method.dispatchEvent(new Event('delivery:courier'));
        showPaymentOptions({ receiptAvailable: false, bankAvailable: data.bankAvailable === true });
        byId('pay-receipt').checked = byId('pay-bank').checked = false;
        byId('payment-pending').hidden = retry.hidden = true;
        byId('payment-contact').hidden = data.bankAvailable === true;
        const help = byId('payment-help');
        help.removeAttribute('role');
        help.hidden = false;
        help.textContent = status.textContent = data.error;
    }

    function showPaymentPlan(data) {
        // All amounts, including the rounded deposit and the courier fee, come from this quote.
        const plan = data.payment;
        payment.value = plan.choice;
        showPaymentOptions(plan, data.total);
        byId('payment-pending').hidden = true;
        if (paymentBlocked(plan)) return;
        const full = plan.choice === 'BankTransfer';
        const split = plan.choice === 'BankSplit';
        const before = full ? data.total : plan.deposit;
        const after = full ? null : plan.deposit ? plan.rest : data.total;
        const details = [];
        byId('plan-first').hidden = !before;
        byId('plan-final').hidden = !after;
        if (before) {
            const label = byId('plan-first-label');
            label.textContent = full ? label.dataset.full : label.dataset.deposit;
            byId('plan-first-amount').textContent = euro(before);
            details.push([label.textContent, euro(before), byId('plan-first-when').textContent].join(' · '));
        }
        if (after) {
            const label = byId('plan-final-label');
            const when = byId('plan-final-when');
            // With no advance, the courier collects its own fee separately from COD.
            if (!before && Number(method.value) >= 2 && !data.freeDelivery) {
                label.textContent = label.dataset.combined;
                when.textContent = when.dataset.breakdown.replace('{0}', euro(data.goods)).replace('{1}', euro(data.delivery));
            } else {
                label.textContent = split ? label.dataset.bank : byId('pay-receipt-label').textContent;
                when.textContent = byId(split ? 'pay-bank-when' : 'pay-receipt-when').textContent;
            }
            byId('plan-final-amount').textContent = euro(after);
            details.push([label.textContent, euro(after), when.textContent].join(' · '));
        }
        byId('payment-plan').hidden = false;
        byId('review-payment').textContent = details.join('\n');
        byId('review-bank').hidden = !before;
    }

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
            return node;
        }
        append(description, 'strong', line.name);
        if (line.variant) append(description, 'small', line.variant);
        append(description, 'small', line.quantity + ' × ' + euro(line.price));
        if (!line.manufacture) append(description, 'small', line.availability);
        row.append(description);
        append(row, 'strong', euro(line.total));
        if (line.manufacture) append(row, 'small', [line.manufacture, line.production].filter(Boolean).join(' ')).className = 'order-make-notice';
        return row;
    }

    function showQuote(data) {
        byId('checkout-lines').replaceChildren(...data.lines.map(lineView));
        if (data.timing) form.dispatchEvent(new CustomEvent('checkout:timing', { detail: data.timing }));
        byId('quote-count').textContent = data.itemCount;
        byId('quote-before').textContent = data.beforeDiscount;
        byId('quote-goods').textContent = data.goods;
        const discount = byId('quote-discount');
        discount.textContent = data.discount || '';
        discount.closest('.order-saving').hidden = !data.discount;
        const shipping = byId('quote-delivery');
        shipping.textContent = data.freeDelivery ? shipping.dataset.free : euro(data.delivery);
        byId('quote-total').textContent = euro(data.total);
        byId('quote-address').textContent = data.address || '';
        showPaymentPlan(data);
        const badge = document.querySelector('.algara-cart-btn .badge');
        if (badge) badge.textContent = data.itemCount;
    }

    function schedule(paymentChange = false) {
        ++version;
        // A retry or new courier quote supersedes the last refusal, even during the debounce.
        if (fallback?.value && method.value !== '1') method.dispatchEvent(new Event('delivery:courier'));
        clearTimeout(timer);
        request?.abort();
        if (!review.hidden) edit();
        token.value = '';
        next.disabled = submit.disabled = true;
        retry.hidden = true;
        field('Address').required = method.value === '1' || method.dataset.destination === 'address';
        byId('quote-delivery').textContent = byId('quote-total').textContent = '—';
        byId('quote-address').textContent = '';
        byId('payment-plan').hidden = true;
        const note = byId('payment-note');
        note.textContent = note.dataset.default;
        // Preserve an explicit transfer, otherwise only pickup can default to a card terminal.
        if (cartPolicy && (!cartPolicy.bankAvailable || !bankSelected())) {
            payment.value = storePos(cartPolicy) ? 'StorePos' : '';
        } else if (!cartPolicy && (!payment.value || payment.value === 'StorePos')) {
            payment.value = 'OnReceipt';
        }
        byId('payment-pending').hidden = !payment.value;
        if (paymentChange !== true) showPaymentOptions(cartPolicy);
        else {
            // Keep the focused radio available while the new quote is loading.
            byId('payment-deposit').hidden = byId('payment-help').hidden = byId('payment-contact').hidden = true;
            byId('pay-split-amount').textContent = byId('pay-full-amount').textContent = '—';
            const timing = byId('payment-timing');
            if (!bankSelected()) timing.hidden = timing.disabled = true;
        }
        status.textContent = '';
        if (payment.value) timer = setTimeout(calculate, 700);
    }

    async function calculate() {
        const current = version;
        const office = method.dataset.destination === 'office';
        if (!method.value || (method.value !== '0' && (!value('City') || !value('SettlementCode') ||
            (office ? !value('OfficeCode') : method.value !== '1' && !value('Address'))))) return;
        // Only the quote inputs are sent here. Contacts and optional account details stay in the form.
        const body = new URLSearchParams();
        for (const name of [...quoteFields, 'SubmissionToken', '__RequestVerificationToken']) {
            body.set(name, value(name));
        }
        if (method.value === '1' && fallback?.value && !fallback.disabled) body.set(fallback.name, fallback.value);
        status.textContent = form.dataset.loading;
        request = new AbortController();
        try {
            const response = await fetch(form.dataset.quoteUrl, {
                method: 'POST', credentials: 'same-origin', body, signal: request.signal
            });
            if (!response.ok) throw new Error('quote');
            const data = await response.json();
            if (current !== version) return;
            // A fresh quote can reflect a basket edited in another tab.
            if (typeof data.cartCashRestricted === 'boolean') {
                cartPolicy = data.cartCashRestricted
                    ? cashLimitPolicy((data.payment?.bankAvailable ?? data.bankAvailable) === true, data.cartStorePosAvailable === true)
                    : undefined;
            }
            if (data.error) {
                if (typeof data.cartCashRestricted === 'boolean' && payment.value === 'StorePos' && !storePos(cartPolicy)) {
                    // A reduced basket or a deactivated terminal invalidated the previous POS selection.
                    schedule();
                    return;
                }
                if (data.cashOnDeliveryLimit === true) {
                    if (storePos(cartPolicy) && payment.value !== 'StorePos' && (!bankSelected() || !cartPolicy.bankAvailable)) {
                        // The basket crossed the limit after rendering. Request the pickup price once with POS.
                        schedule();
                        return;
                    }
                    if (cartPolicy) payment.value = '';
                    showCashLimit(data);
                    return;
                }
                if (fallback && Number(method.value) >= 2)
                    method.dispatchEvent(new CustomEvent('delivery:courier', { detail: data.transportFallbackToken }));
                status.textContent = data.error;
                retry.hidden = false;
                return;
            }
            const plan = data.payment;
            if (!Array.isArray(data.lines) || !data.lines.length || !data.total ||
                !['OnReceipt', 'StorePos', 'BankTransfer', 'BankSplit'].includes(plan?.choice) ||
                plan.choice === 'StorePos' && !storePos(plan) ||
                typeof plan.bankAvailable !== 'boolean' || typeof plan.receiptAvailable !== 'boolean' ||
                plan.choice === 'BankSplit' && (!plan.deposit || !plan.rest))
                throw new Error('quote');
            if (paymentBlocked(plan)) {
                showQuote(data);
                status.textContent = byId('payment-help').textContent;
                retry.hidden = false;
                return;
            }
            const onCollection = plan.choice === 'StorePos' || plan.choice === 'OnReceipt';
            const allowed = onCollection
                ? (plan.choice === 'StorePos' || cashAvailable(plan) && !cartPolicy) && (!plan.deposit || plan.rest)
                : plan.bankAvailable;
            if (!data.token || typeof data.token !== 'string' || !allowed)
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

    function showSplitRequest() {
        const request = field('RequestSplit');
        byId('review-split').hidden = !request?.checked || request.disabled;
    }

    function displayReview() {
        byId('review-name').textContent = value('FirstName') + ' ' + value('LastName');
        byId('review-email').textContent = value('Email');
        byId('review-phone').textContent = value('Phone');
        byId('review-method').textContent = method.dataset.label;
        byId('review-address').textContent = reviewAddress();
        showSplitRequest();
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
    const edited = new WeakMap();
    for (const event of ['input', 'change']) {
        form.addEventListener(event, e => {
            const name = e.target.name;
            if (quoteFields.includes(name)) {
                // Blurring a quoted address fires change after input. Moving the payment
                // controls again on pointer-down would swallow the customer's first click.
                const duplicate = event === 'change' && edited.get(e.target) === e.target.value;
                if (event === 'input') edited.set(e.target, e.target.value);
                else edited.delete(e.target);
                if (!duplicate) schedule();
            }
            else if (name === 'PaymentChoice' || name === 'TransferTiming') {
                if (event === 'change' && e.target.checked) {
                    payment.value = name === 'PaymentChoice' && e.target.value === 'BankTransfer' && splitAvailable
                        ? 'BankSplit' : e.target.value;
                    schedule(true);
                }
            }
            else if (name === 'RequestSplit') {
                // This preference is submitted with the order only. It never requests a new quote.
                if (!review.hidden) {
                    showSplitRequest();
                    terms.checked = false;
                }
            }
            else if (!review.hidden && e.target !== terms) edit();
            if (name === 'Password' || name === 'ConfirmPassword') field('ConfirmPassword').setCustomValidity('');
        });
    }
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
