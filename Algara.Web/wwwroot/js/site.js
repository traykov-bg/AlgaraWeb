// Algara — site.js

(function () {
    'use strict';

    // ════════════════════════════════════════════════════════
    //  Live-search dropdown
    // ════════════════════════════════════════════════════════
    var searchInput    = document.getElementById('algaraSearchInput');
    var searchDropdown = document.getElementById('algaraSearchDropdown');
    var searchForm     = document.getElementById('algaraSearchForm');

    if (!searchInput || !searchDropdown || !searchForm) return;

    var searchOptions = searchForm.dataset || {};

    var debounceTimer = null;
    var requestId = 0;

    // Close previous matches immediately. Responses can arrive out of order.
    searchInput.addEventListener('input', function () {
        hideDropdown();
        var q = this.value.trim();
        if (q.length < 2) return;
        debounceTimer = setTimeout(function () { fetchResults(q); }, 280);
    });

    // Fetch резултати от /Product/Search
    function fetchResults(q) {
        var id = ++requestId;
        fetch((searchOptions.searchUrl || '/Product/Search') + '?q=' + encodeURIComponent(q))
            .then(function (r) { return r.ok === false ? [] : r.json(); })
            .then(function (items) { if (id === requestId) renderDropdown(items, q); })
            .catch(function () { if (id === requestId) hideDropdown(); });
    }

    // Рендерираме dropdown-а
    function renderDropdown(items, q) {
        if (!items || items.length === 0) {
            hideDropdown();
            return;
        }

        var html = '<ul class="algara-sd-list">';
        items.forEach(function (item) {
            var imgHtml = item.imageUrl
                ? '<img src="' + escHtml(item.imageUrl) + '" class="algara-sd-img" alt="" loading="lazy" />'
                : '<div class="algara-sd-img algara-sd-img--ph"></div>';

            var catHtml = item.category
                ? '<span class="algara-sd-cat">' + escHtml(item.category) + '</span> &middot; '
                : '';

            html += '<li>'
                +   '<a href="' + escHtml(item.url) + '" class="algara-sd-link">'
                +     imgHtml
                +     '<div class="algara-sd-body">'
                +       '<div class="algara-sd-name">' + highlight(item.name, q) + '</div>'
                +       '<div class="algara-sd-meta">' + catHtml + formatPrice(item.price) + ' €</div>'
                +     '</div>'
                +   '</a>'
                + '</li>';
        });
        html += '</ul>';

        html += '<div class="algara-sd-footer">'
             +    '<a href="' + escHtml(searchOptions.catalogUrl || '/Product') + '?q=' + encodeURIComponent(q) + '" class="algara-sd-all">'
             +      escHtml(searchOptions.searchAllLabel || 'Виж всички резултати за') + ' \u201E' + escHtml(q) + '\u201C'
             +    '</a>'
             +  '</div>';

        searchDropdown.innerHTML = html;
        searchDropdown.classList.add('is-open');
    }

    function hideDropdown() {
        clearTimeout(debounceTimer);
        ++requestId;
        searchDropdown.classList.remove('is-open');
        searchDropdown.innerHTML = '';
    }

    function dismissOutside(e) {
        var wrapper = searchInput.closest('.algara-search-wrapper');
        if (wrapper && !wrapper.contains(e.target)) {
            hideDropdown();
        }
    }
    document.addEventListener('click', dismissOutside);
    document.addEventListener('focusin', dismissOutside);

    // Focus a real link so Enter, Tab and opening in another tab keep working.
    document.addEventListener('keydown', function (e) {
        if (e.target !== searchInput && !searchDropdown.contains(e.target)) return;
        if (e.key === 'Escape') {
            if (searchDropdown.innerHTML) e.preventDefault();
            searchInput.focus();
            hideDropdown();
            return;
        }
        if (!searchDropdown.innerHTML || (e.key !== 'ArrowUp' && e.key !== 'ArrowDown')) return;
        e.preventDefault();
        var targets = [searchInput].concat(Array.from(searchDropdown.querySelectorAll('a')));
        var direction = e.key === 'ArrowDown' ? 1 : -1;
        targets[(targets.indexOf(e.target) + targets.length + direction) % targets.length].focus();
    });

    // При фокус — показваме пак ако има текст
    searchInput.addEventListener('focus', function () {
        var q = this.value.trim();
        if (q.length >= 2 && searchDropdown.innerHTML === '') {
            fetchResults(q);
        }
    });

    // ── Помощни функции ──────────────────────────────────────

    function escHtml(str) {
        return String(str)
            .replace(/&/g, '&amp;')
            .replace(/</g, '&lt;')
            .replace(/>/g, '&gt;')
            .replace(/"/g, '&quot;');
    }

    // Маркира търсения текст в bold
    function highlight(text, q) {
        var pattern = q.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');
        return String(text).split(new RegExp('(' + pattern + ')', 'gi'))
            .map(function (part, i) { return i % 2 ? '<strong>' + escHtml(part) + '</strong>' : escHtml(part); })
            .join('');
    }

    // Запазва центовете и форматира според езика на страницата.
    function formatPrice(price) {
        return new Intl.NumberFormat(searchOptions.priceLocale || document.documentElement.lang || 'bg', {
            minimumFractionDigits: 2,
            maximumFractionDigits: 2
        }).format(price);
    }

})();

// Keep the current form in the page while switching the surrounding storefront language.
function algaraTranslateNavigation(page) {
    // Preserve the live search listeners when the navigation labels change.
    const search = document.getElementById('algaraSearchForm');
    const replacement = page.getElementById('algaraSearchForm');
    search.dataset.searchAllLabel = replacement.dataset.searchAllLabel;
    search.querySelector('input').placeholder = replacement.querySelector('input').placeholder;
    for (const selector of ['input', 'button']) {
        search.querySelector(selector).setAttribute('aria-label', replacement.querySelector(selector).getAttribute('aria-label'));
    }
    replacement.closest('.algara-search-wrapper').replaceWith(search.closest('.algara-search-wrapper'));
    for (const selector of ['.store-skip', '.store-nav', '.store-footer']) {
        document.querySelector(selector).replaceWith(page.querySelector(selector));
    }
    const login = document.getElementById('loginModal');
    const localized = page.getElementById('loginModal');
    if (login && localized) login.replaceWith(localized);
    document.documentElement.lang = page.documentElement.lang;
    document.title = page.title;
}
