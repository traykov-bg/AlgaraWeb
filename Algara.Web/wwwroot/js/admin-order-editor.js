(() => {
    'use strict';
    const { cents, total, split } = window.AlgaraOrderAmounts;
    const currency = new Intl.NumberFormat(document.documentElement.lang || 'bg', { style: 'currency', currency: 'EUR' });
    const money = value => value == null ? '—' : currency.format(value / 100);

    function staffTotals(form) {
        const lines = Array.from(form.querySelectorAll('[data-staff-line]'), row => {
            const item = { price: row.dataset.price, quantity: row.querySelector('[data-quantity]').value };
            row.querySelector('[data-line-total]').textContent = money(total([item], '0'));
            return item;
        });
        for (const service of form.querySelectorAll('[data-offer-service], [data-agreed-service]')) {
            const price = service.dataset.agreedService ?? service.querySelector('[data-field="Amount"]').value;
            lines.push({ price, quantity: 1, service: true });
        }
        form.querySelector('[data-items-total]').textContent = money(total(lines, '0'));
    }

    function updateStock(form) {
        const standard = new Map();
        const duplicates = new Set();
        const rows = Array.from(form.querySelectorAll('[data-manufacture]'), checkbox => {
            const row = checkbox.closest('.order-edit-line');
            const comment = row.querySelector('[data-field="Comment"]');
            if (comment) comment.required = checkbox.checked;
            const key = row.querySelector('[name$=".ProductN"]').value + '/' + row.querySelector('[name$=".VariantN"]').value;
            if (!checkbox.checked) {
                const quantity = Number(row.querySelector('[name$=".Quantity"]').value);
                if (standard.has(key) && form.hasAttribute('data-staff-editor')) duplicates.add(key);
                standard.set(key, (standard.get(key) || 0) + quantity);
            }
            return { key, custom: checkbox.checked, label: row.querySelector('[data-line-stock]') };
        });
        for (const { key, custom, label } of rows) {
            if (!label) continue;
            const available = label.dataset.available === '' || label.dataset.available == null ? null : Number(label.dataset.available);
            const ordered = standard.get(key);
            const shortage = !custom && (available == null || available < ordered);
            const backorder = shortage && available != null && label.dataset.backorder === 'true';
            label.classList.toggle('oe-short', shortage && !backorder);
            if (custom) label.textContent = 'Индивидуална изработка без складова резервация. Опишете заданието и изберете магазин или собствен транспорт.';
            else if (available == null) label.textContent = 'Наличността е неизвестна. Проверете я преди стандартна продажба.';
            else if (backorder) label.textContent = 'Свободни ' + available + ' бр. За изработка по стандартния модел · ' + (ordered - available) + ' бр.';
            else if (shortage) label.textContent = 'Недостатъчна наличност. След резервите са свободни ' + available + ' от нужните ' + ordered + ' бр.';
            else label.textContent = 'Свободна наличност · ' + available + ' бр.';
            if (!custom && duplicates.has(key)) {
                label.classList.toggle('oe-short', true);
                label.textContent += ' Обединете стандартните количества в един ред.';
            }
        }
    }

    function splitTotals(form) {
        const goods = Array.from(form.querySelectorAll('[data-split-good]'), row => {
            const input = row.querySelector('input');
            return { price: row.dataset.price, units: input.value, ready: Number(input.max), ordered: Number(row.dataset.ordered) };
        });
        const services = Array.from(form.querySelectorAll('[data-split-service]'), row =>
            ({ price: row.dataset.price, amount: row.querySelector('input').value }));
        const payment = form.querySelector('[data-split-payment]');
        const result = split(goods, services, payment && { paid: payment.dataset.paid, amount: payment.querySelector('input').value });
        const preview = form.querySelector('[data-split-estimate]'), warning = form.querySelector('[data-split-error]');
        warning.hidden = !result.error;
        preview.hidden = !!result.error;
        if (result.error) {
            warning.textContent = {
                quantity: 'Изберете само готови количества.',
                empty: 'Във всяка поръчка трябва да остане поне един артикул.',
                service: 'Разпределете сума от нула до стойността на услугата с най-много два десетични знака.',
                payment: 'Разпределете сума от нула до общо платеното с най-много два десетични знака.'
            }[result.error];
            return;
        }
        preview.querySelector('[data-separated]').textContent = money(result.separated);
        preview.querySelector('[data-remaining]').textContent = money(result.remaining);
        if (payment) {
            preview.querySelector('[data-separated-paid]').textContent = money(result.separatedPaid);
            preview.querySelector('[data-remaining-paid]').textContent = money(result.remainingPaid);
        }
    }

    function bindDestination(block, form) {
        const method = block.querySelector('[data-method]'), city = block.querySelector('[data-city]');
        const office = block.querySelector('[data-office]'), amount = form.elements.namedItem('DeliveryAmount');
        const update = event => {
            const pickup = method.value === '0', isOffice = ['2', '4'].includes(method.value);
            city.hidden = pickup;
            block.querySelector('[data-staff-office]').hidden = !isOffice;
            block.querySelector('[data-staff-address]').hidden = pickup || isOffice;
            if (amount) {
                amount.readOnly = method.value !== '1';
                if (amount.readOnly && (event || cents(amount.value) == null)) {
                    amount.value = '0.00';
                    amount.dispatchEvent(new Event('input', { bubbles: true }));
                }
            }
        };
        update();
        method.addEventListener('change', update);
        for (const input of [method, city.querySelector('input')]) {
            input.addEventListener('change', () => office.replaceChildren(new Option(office.dataset.empty, '')));
        }
    }

    function attach(form) {
        const staff = form.hasAttribute('data-staff-editor'), splitForm = form.hasAttribute('data-split-editor');
        const email = form.querySelector('[data-recipient-email]'), warning = form.querySelector('[data-guest-warning]');
        const preview = form.querySelector('[data-preview]'), submit = form.querySelector('[data-submit]');
        const agreement = form.querySelector('[type=checkbox][name=CustomerAgreed]');
        const feedback = staff && form.querySelector('[data-agreement-error]');
        const clearFeedback = () => {
            if (!feedback || !feedback.textContent) return;
            feedback.textContent = '';
            agreement.removeAttribute('aria-invalid');
            agreement.classList.remove('input-validation-error');
        };
        if (feedback && agreement) {
            // Only saving requires agreement. Recalculating must also work before the customer agrees.
            form.addEventListener('submit', event => {
                if (event.submitter?.value !== 'submit' || agreement.checked) return;
                event.preventDefault();
                feedback.textContent = feedback.dataset.agreementError;
                agreement.setAttribute('aria-invalid', 'true');
                agreement.focus({ preventScroll: true });
                feedback.scrollIntoView({ block: 'nearest' });
            });
        }
        const update = () => {
            if (staff) staffTotals(form);
            if (!splitForm) updateStock(form);
            if (splitForm && form.querySelector('[name="Reason"]')) splitTotals(form);
            if (warning) warning.hidden = email.value.trim().toLowerCase() === email.dataset.original.trim().toLowerCase();
        };
        const invalidate = event => {
            if (event.target === agreement) {
                clearFeedback();
                return;
            }
            if (event.target.matches('[data-product-search], [data-search]')) return;
            if (preview) {
                preview.hidden = true;
                form.elements.namedItem('PreviewToken').value = '';
                clearFeedback();
                agreement.checked = false;
                if (!staff) agreement.disabled = true;
                const hint = form.querySelector('[data-agreement-help]');
                if (hint) hint.hidden = false;
                form.querySelector('[data-preview-stale]').hidden = false;
                submit.disabled = true;
                submit.hidden = true;
            }
            update();
        };
        // Enter in an ordinary field must never activate the first remove or add-service button.
        form.addEventListener('keydown', event => {
            if (event.key === 'Enter' && event.target.matches('input:not([type=checkbox])')) event.preventDefault();
        });
        if (!staff) form.querySelectorAll('[data-destination]').forEach(block => bindDestination(block, form));
        for (const type of ['input', 'change', 'order-services-changed']) form.addEventListener(type, invalidate);
        if (form.hasAttribute('data-order-editor')) {
            form.addEventListener('click', event => {
                if (event.target.closest('[data-remove], [data-add-service], [data-product-results] button')) invalidate(event);
            });
        }
        update();
        if (preview && !form.querySelector('.input-validation-error, .validation-summary-errors, .field-validation-error')) {
            requestAnimationFrame(() => submit.scrollIntoView({ block: 'nearest' }));
        }
    }
    const init = root => root.querySelectorAll('form.oe-form').forEach(attach);
    init(document);
    document.addEventListener('admin:editor', event => init(event.detail.root));
})();
