(function () {
    'use strict';
    document.addEventListener('DOMContentLoaded', initPromotion);
    document.addEventListener('admin:editor', initPromotion);
    function initPromotion(event) {
        var panel = document.getElementById('promoPicker');
        if (!panel) return;
        var table = document.querySelector('#promoTable tbody');
        var form = panel.closest('form');
        var results = document.getElementById('pickerResults');
        var status = document.getElementById('pickerStatus');
        var search = document.getElementById('pickerSearch');
        var category = document.getElementById('pickerCategory');
        var subCategory = document.getElementById('pickerSubCategory');
        var add = document.getElementById('pickerAdd');
        var open = document.getElementById('openPromoPicker');
        var pending = new Map(), removed = new Map(), lastRemoved = null;
        var request = null, sequence = 0, timer = null, page = 1;

        function rows() { return Array.from(table.querySelectorAll('.promo-row')); }
        function included(id) { return rows().some(function (row) { return row.dataset.productN === id; }); }
        function syncSelection() {
            results.querySelectorAll('.picker-select').forEach(function (cb) {
                var exists = included(cb.dataset.productN);
                cb.disabled = exists || cb.dataset.overlap === 'true';
                if (cb.disabled) pending.delete(cb.dataset.productN);
                cb.checked = exists || pending.has(cb.dataset.productN);
                cb.closest('label').querySelector('.picker-included').hidden = !exists;
            });
            add.disabled = pending.size === 0;
            add.textContent = 'Добави избраните (' + pending.size + ')';
        }
        function reindex() {
            rows().forEach(function (row, index) {
                row.querySelectorAll('[name], [data-valmsg-for]').forEach(function (el) {
                    ['name', 'data-valmsg-for'].forEach(function (attr) {
                        if (el.hasAttribute(attr)) el.setAttribute(attr, el.getAttribute(attr).replace(/ProductRows\[\d+\]/g, 'ProductRows[' + index + ']'));
                    });
                    if (el.name === '__Invariant') el.value = el.value.replace(/ProductRows\[\d+\]/g, 'ProductRows[' + index + ']');
                });
            });
        }
        function changed() {
            reindex();
            document.getElementById('promoEmpty').hidden = rows().length !== 0;
            document.getElementById('includedCount').textContent = rows().length + ' продукта';
            document.getElementById('promoUndo').hidden = lastRemoved === null;
            document.getElementById('checkAll').checked = false;
            syncSelection();
            if (window.algaraPromoRowsChanged) window.algaraPromoRowsChanged();
        }
        function cancelRequest() {
            sequence++;
            clearTimeout(timer);
            if (request) request.abort();
        }
        event.detail?.signal.addEventListener('abort', cancelRequest);
        async function load(nextPage) {
            cancelRequest();
            var ticket = sequence;
            request = new AbortController();
            page = nextPage;
            status.textContent = 'Зареждане…';
            results.replaceChildren();
            var url = new URL(panel.dataset.url, window.location.origin);
            var values = { promotionN: panel.dataset.promotionN, search: search.value, categoryN: category.value,
                subCategoryN: subCategory.value, page: page, startDate: document.getElementById('startDate').value,
                endDate: document.getElementById('endDate').value };
            Object.keys(values).forEach(function (key) { if (values[key] !== '') url.searchParams.set(key, values[key]); });
            try {
                var response = await fetch(url, { signal: request.signal, cache: 'no-store', credentials: 'same-origin', headers: { 'X-Requested-With': 'XMLHttpRequest' } });
                if (!response.ok || response.redirected) throw new Error('Search failed');
                var html = await response.text();
                if (ticket !== sequence || panel.hidden) return;
                // Trusted same-origin Razor fragment; catalog strings are HTML-encoded by Razor.
                results.innerHTML = html;
                if (!results.querySelector('.picker-rows')) throw new Error('Invalid search response');
                status.textContent = '';
                syncSelection();
            } catch (error) {
                if (ticket !== sequence || error.name === 'AbortError') return;
                results.replaceChildren();
                status.textContent = 'Каталогът не може да се зареди. Опитайте „Обнови резултатите“. Въведените данни са запазени.';
            }
        }
        function refresh() { if (!panel.hidden) load(1); }
        function filterSubCategories() {
            Array.from(subCategory.options).forEach(function (option) {
                var available = !option.value || !category.value || option.dataset.category === category.value;
                option.hidden = !available;
                option.disabled = !available;
            });
        }
        open.addEventListener('click', function () {
            panel.hidden = false;
            open.setAttribute('aria-expanded', 'true');
            load(1);
            search.focus();
        });
        document.getElementById('closePromoPicker').addEventListener('click', function () {
            panel.hidden = true;
            open.setAttribute('aria-expanded', 'false');
            cancelRequest();
            open.focus();
        });
        search.addEventListener('input', function () {
            cancelRequest();
            results.replaceChildren();
            status.textContent = 'Зареждане…';
            timer = setTimeout(function () { load(1); }, 300);
        });
        category.addEventListener('change', function () { subCategory.value = ''; filterSubCategories(); refresh(); });
        subCategory.addEventListener('change', refresh);
        ['startDate', 'endDate'].forEach(function (id) {
            document.getElementById(id).addEventListener('change', function () {
                pending.clear();
                syncSelection();
                refresh();
            });
        });
        document.getElementById('pickerRetry').addEventListener('click', function () { load(page); });
        results.addEventListener('click', function (event) {
            var button = event.target.closest('[data-picker-page]');
            if (button && !button.disabled) load(Number(button.dataset.pickerPage));
        });
        results.addEventListener('change', function (event) {
            var cb = event.target.closest('.picker-select');
            if (!cb || cb.disabled) return;
            var id = cb.dataset.productN;
            if (cb.checked) {
                var template = results.querySelector('.picker-rows');
                var row = Array.from(template.content.querySelectorAll('.promo-row')).find(function (r) { return r.dataset.productN === id; });
                if (row) pending.set(id, row.cloneNode(true));
            } else pending.delete(id);
            syncSelection();
        });
        add.addEventListener('click', function () {
            pending.forEach(function (row, id) {
                if (included(id)) return;
                row = removed.get(id) || row;
                removed.delete(id);
                if (lastRemoved === id) lastRemoved = null;
                row.classList.remove('d-none');
                row.querySelector('.row-include').checked = true;
                table.appendChild(row);
            });
            pending.clear();
            document.getElementById('productSearch').value = '';
            changed();
            status.textContent = 'Избраните продукти са добавени в черновата. Задайте отстъпките и запишете промоцията.';
        });
        table.addEventListener('click', function (event) {
            var button = event.target.closest('.row-remove');
            if (!button) return;
            var row = button.closest('.promo-row');
            lastRemoved = row.dataset.productN;
            removed.set(lastRemoved, row);
            row.remove();
            changed();
            document.getElementById('promoUndoButton').focus();
        });
        document.getElementById('promoUndoButton').addEventListener('click', function () {
            if (lastRemoved === null) return;
            var row = removed.get(lastRemoved);
            if (row && !included(lastRemoved)) table.appendChild(row);
            removed.delete(lastRemoved);
            lastRemoved = null;
            changed();
            if (row) row.querySelector('.row-remove').focus();
        });
        form.addEventListener('submit', reindex);
        // Server-side field errors are placed beside their original submitted row.
        var error = form.querySelector('.field-validation-error');
        if (error) {
            var field = form.querySelector('[name="' + error.dataset.valmsgFor + '"]:not([type="hidden"])');
            if (!field || field.readOnly) field = error.closest('tr')?.querySelector('input:not([type="hidden"]):not([readonly])');
            if (field) field.focus();
        } else {
            var summary = form.querySelector('.validation-summary-errors');
            if (summary) summary.focus();
        }
        filterSubCategories();
        changed();
    }
}());
