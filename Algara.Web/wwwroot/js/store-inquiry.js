(function () {
    'use strict';

    function validateFiles(files, maxCount, maxBytes, accept) {
        if (files.length > maxCount) return 'limit';
        const extensions = accept.toLowerCase().split(',');
        for (const file of files) {
            const extension = file.name.slice(file.name.lastIndexOf('.')).toLowerCase();
            if (file.size <= 0 || file.size > maxBytes || !extensions.includes(extension)) return 'file';
        }
        return null;
    }

    // HTML form submissions normalise line breaks before the server checks string lengths.
    function submittedLength(value) {
        return value.replace(/\r\n?|\n/g, '\r\n').length;
    }

    function reviewValues(fields) {
        const entries = [];
        for (const field of fields) {
            const value = field.value.trim();
            if (value) entries.push([field.labels[0].textContent.replace(/\s*\*\s*$/, '').trim(), value]);
        }
        return entries;
    }

    if (typeof module !== 'undefined' && module.exports) {
        module.exports = { validateFiles, submittedLength, reviewValues, attachments };
        return;
    }

    function element(tag, text, className) {
        const node = document.createElement(tag);
        if (text) node.textContent = text;
        if (className) node.className = className;
        return node;
    }

    function fileRow(file) {
        const row = element('div', null, 'inquiry-file-row');
        const size = file.size < 1048576 ? Math.ceil(file.size / 1024) + ' KB' : (file.size / 1048576).toFixed(1) + ' MB';
        row.append(element('span', file.name), element('small', size));
        return row;
    }

    function attachments(area) {
        const picker = area.querySelector('input[type=file]');
        const drop = area.querySelector('label');
        const list = area.querySelector('[data-file-list]');
        const error = area.querySelector('[role=alert]');
        const options = area.dataset;
        let files = [];

        // Browsers without writable FileLists keep the standard multiple-file input.
        if (typeof DataTransfer !== 'function') return;

        function update(next) {
            const problem = validateFiles(next, Number(options.fileLimit), Number(options.fileMax), picker.accept);
            error.textContent = problem ? options[problem + 'Message'] : '';
            if (!problem) files = next;

            // Keep the native multipart form and the rendered list in sync, including after a rejected batch.
            const transfer = new DataTransfer();
            list.replaceChildren();
            files.forEach((file, index) => {
                transfer.items.add(file);
                const row = fileRow(file);
                const remove = element('button', '×');
                remove.type = 'button';
                remove.setAttribute('aria-label', options.remove + ' ' + file.name);
                remove.addEventListener('click', () => {
                    update(files.filter((_, position) => position !== index));
                    (list.querySelectorAll('button')[index] || picker).focus();
                });
                row.append(remove);
                list.append(row);
            });
            picker.files = transfer.files;
        }

        try {
            update(Array.from(picker.files));
        } catch {
            list.replaceChildren();
            return;
        }
        picker.classList.add('visually-hidden');
        area.addEventListener('change', event => {
            if (event.target === picker) update([...files, ...picker.files]);
        });
        drop.addEventListener('dragover', event => {
            event.preventDefault();
            drop.classList.add('is-over');
        });
        drop.addEventListener('dragleave', () => drop.classList.remove('is-over'));
        drop.addEventListener('drop', event => {
            event.preventDefault();
            drop.classList.remove('is-over');
            update([...files, ...event.dataTransfer.files]);
        });
    }

    function initialize(form, restoreReview = false) {
        const dialog = form.querySelector('#measureDialog');
        const guide = form.querySelector('[data-measure]');
        if (typeof dialog.showModal === 'function') {
            guide.hidden = false;
            guide.addEventListener('click', () => dialog.showModal());
            dialog.querySelector('[data-measure-close]').addEventListener('click', () => dialog.close());
        }

        for (const image of form.querySelectorAll('img')) {
            image.addEventListener('error', () => { image.hidden = true; });
            if (image.complete && !image.naturalWidth) image.hidden = true;
        }

        const next = form.querySelector('[data-inquiry-next]');
        if (!next) return;
        const inputs = form.querySelector('[data-inquiry-fields]');
        const fields = form.querySelectorAll('[data-review-field]');
        const area = form.querySelector('[data-inquiry-files]');
        const picker = area.querySelector('input[type=file]');
        const review = form.querySelector('[data-inquiry-review]');
        const summary = review.querySelector('dl');
        const send = form.querySelector('[data-inquiry-send]');
        const edit = form.querySelector('[data-inquiry-edit]');
        const title = form.querySelector('h1');

        function showReview(visible) {
            inputs.hidden = visible;
            next.disabled = visible;
            review.hidden = !visible;
            send.disabled = !visible;
            form.querySelector('[data-edit-title]').hidden = visible;
            form.querySelector('[data-edit-intro]').hidden = visible;
            form.querySelector('[data-review-title]').hidden = !visible;
            form.querySelector('[data-review-intro]').hidden = !visible;
        }

        function focusTitle() {
            title.focus({ preventScroll: true });
            form.scrollIntoView({ block: 'start' });
        }

        function validate() {
            for (const field of fields) {
                const missing = field.required && !field.value.trim();
                const long = submittedLength(field.value) > field.maxLength;
                field.setCustomValidity(missing ? form.dataset.required :
                    long ? form.dataset.tooLong + ' (' + field.maxLength + ')' : '');
            }
            return form.reportValidity();
        }

        function addSummary(label, value) {
            const row = element('div');
            const details = element('dd');
            details.append(value);
            row.append(element('dt', label), details);
            summary.append(row);
        }

        function preview() {
            summary.replaceChildren();
            for (const [label, value] of reviewValues(fields)) addSummary(label, value);
            if (picker.files.length) {
                const rows = document.createDocumentFragment();
                for (const file of picker.files) rows.append(fileRow(file));
                addSummary(area.dataset.caption, rows);
            }
            showReview(true);
        }

        attachments(area);
        edit.addEventListener('click', () => {
            showReview(false);
            focusTitle();
        });
        inputs.addEventListener('input', event => {
            event.target.setCustomValidity('');
            if (!review.hidden) showReview(false);
        });
        form.addEventListener('invalid', () => {
            if (!review.hidden) showReview(false);
        }, true);

        form.addEventListener('submit', event => {
            const sending = !review.hidden && event.submitter === send;
            if (changingLanguage || !validate()) {
                event.preventDefault();
                return;
            }
            if (sending) {
                send.disabled = true;
                return;
            }
            event.preventDefault();
            preview();
            focusTitle();
        });

        form.querySelector('[data-direct-submit]').hidden = true;
        form.querySelector('[data-preview-label]').hidden = false;
        if (restoreReview && validate()) preview();
    }

    // Only the language selector is posted. Keep the draft and the original submission
    // token in this tab, and move the native file input rather than serialising uploads.
    function translatePage(page, form) {
        const translated = page.querySelector('[data-store-inquiry]');
        const sameChoice = translated && ['ProductN', 'VariantN', 'Quantity'].every(name =>
            translated.elements[name].value === form.elements[name].value);
        if (!sameChoice || !translated.querySelector('[data-inquiry-next]')) throw new Error();

        const wasReview = !form.querySelector('[data-inquiry-review]').hidden;
        for (const field of form.querySelectorAll('[data-review-field]')) {
            if (field.value !== field.defaultValue || form.querySelector('[data-inquiry-error]')) {
                translated.elements[field.name].value = field.value;
            }
        }
        translated.querySelector('#Consent').checked = form.querySelector('#Consent').checked;
        translated.elements.SubmissionToken.value = form.elements.SubmissionToken.value;

        // Preserve the live search listeners when the navigation labels change.
        const search = document.getElementById('algaraSearchForm');
        const replacement = page.getElementById('algaraSearchForm');
        search.dataset.searchAllLabel = replacement.dataset.searchAllLabel;
        search.querySelector('input').placeholder = replacement.querySelector('input').placeholder;
        for (const selector of ['input', 'button']) {
            search.querySelector(selector).setAttribute('aria-label', replacement.querySelector(selector).getAttribute('aria-label'));
        }
        replacement.replaceWith(search);
        for (const selector of ['.store-skip', '.store-nav', '.store-footer']) {
            document.querySelector(selector).replaceWith(page.querySelector(selector));
        }
        // The sign-in dialog has its own listeners. Update the copy without replacing live controls.
        const login = document.getElementById('loginModal');
        const localized = page.getElementById('loginModal');
        if (login && localized) {
            for (const selector of ['.modal-title', 'label', 'a', '#loginModalSubmit', '.text-muted', '.algara-external-divider']) {
                const labels = localized.querySelectorAll(selector);
                login.querySelectorAll(selector).forEach((label, index) => {
                    if (labels[index]) label.textContent = labels[index].textContent;
                });
            }
            const providers = localized.querySelector('.algara-external-auth');
            if (providers) login.querySelector('.algara-external-auth')?.replaceWith(providers);
        }
        document.documentElement.lang = page.documentElement.lang;
        document.title = page.title;
        translated.elements.Files.replaceWith(form.elements.Files);
        form.replaceWith(translated);
        initialize(translated, wasReview);
        translated.querySelector('h1').focus({ preventScroll: true });
    }

    let changingLanguage = false;
    document.addEventListener('submit', async event => {
        const selector = event.target;
        if (!selector.matches('.algara-language-selector') || !event.submitter) return;
        const form = document.querySelector('[data-store-inquiry]');
        if (!form.querySelector('[data-inquiry-next]')) return;
        selector.elements.returnUrl.value = form.dataset.newUrl;
        const dirty = form.elements.Files.files.length || form.querySelector('#Consent').checked ||
            form.querySelector('[data-inquiry-error]') ||
            Array.from(form.querySelectorAll('[data-review-field]')).some(field => field.value !== field.defaultValue);
        if (!dirty) return;
        event.preventDefault();
        if (changingLanguage || event.submitter.value === document.documentElement.lang) return;
        changingLanguage = true;
        try {
            const data = new FormData(selector);
            data.set('language', event.submitter.value);
            const menu = document.getElementById('storeMenu');
            const closing = menu.classList.contains('show') ? new Promise(resolve => {
                menu.addEventListener('hidden.bs.modal', resolve, { once: true });
                bootstrap.Modal.getInstance(menu).hide();
            }) : null;
            const response = await fetch(selector.action, { method: 'POST', body: data, mode: 'same-origin' });
            if (!response.ok) throw new Error();
            const page = new DOMParser().parseFromString(await response.text(), 'text/html');
            if (page.documentElement.lang !== data.get('language')) throw new Error();
            await closing;
            translatePage(page, form);
        } catch {
            form.querySelector('[data-language-alert]').textContent = form.dataset.languageError;
        } finally {
            changingLanguage = false;
        }
    });

    initialize(document.querySelector('[data-store-inquiry]'));
    window.addEventListener('pageshow', event => {
        if (!event.persisted) return;
        const review = document.querySelector('[data-inquiry-review]');
        review.querySelector('[data-inquiry-send]').disabled = review.hidden;
    });
})();
