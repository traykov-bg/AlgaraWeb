(() => {
    'use strict';

    const sidebar = document.getElementById('admin-sidebar');
    const nav = document.getElementById('admin-nav');
    const toggle = document.querySelector('.admin-toggle');
    const compactKey = 'algara.admin.compact';
    const desktop = window.matchMedia('(min-width: 992px)');

    // Both layouts are fixed, so Bootstrap's position-based resize check cannot dismiss this drawer.
    desktop.addEventListener('change', event => {
        if (event.matches) window.bootstrap?.Offcanvas.getInstance(sidebar)?.hide();
    });
    sidebar.addEventListener('shown.bs.offcanvas', () => {
        nav.querySelector('[aria-current]')?.scrollIntoView({ block: 'nearest' });
    });

    function setCompact(value) {
        document.body.classList.toggle('admin-compact', value);
        toggle.title = value ? 'Разгъни менюто' : 'Свий менюто';
        toggle.setAttribute('aria-label', toggle.title);
        toggle.setAttribute('aria-expanded', String(!value));
        try { sessionStorage.setItem(compactKey, String(value)); } catch { /* Optional preference. */ }
    }

    try { setCompact(sessionStorage.getItem(compactKey) === 'true'); } catch { /* Keep the expanded rail. */ }
    toggle.addEventListener('click', () => setCompact(!document.body.classList.contains('admin-compact')));
    nav.addEventListener('click', event => {
        const heading = event.target.closest('summary');
        if (!heading || !desktop.matches || !document.body.classList.contains('admin-compact')) return;
        event.preventDefault();
        setCompact(false);
        heading.parentElement.open = true;
    });
    nav.querySelectorAll('details').forEach(section => {
        section.addEventListener('toggle', () => {
            if (section.open) section.scrollIntoView({ block: 'nearest' });
        });
    });

    // The server already applied the staff permission checks to these links.
    const options = Array.from(nav.querySelectorAll('a[href]'), anchor => ({
        title: anchor.querySelector?.('span')?.textContent.trim() || anchor.textContent.trim(),
        group: anchor.closest('details')?.querySelector('summary').textContent.trim() || '',
        href: anchor.href,
        query: anchor.dataset.query
    }));
    const dialog = document.querySelector('.admin-search');
    const opener = document.querySelector('.admin-find');
    const input = dialog.querySelector('input[type="search"]');
    const results = document.getElementById('admin-results');

    if (!options.length || !dialog.showModal) return;
    if (!options.some(option => option.query)) {
        opener.querySelector('span').textContent = 'Търси раздел…';
        input.placeholder = 'Име на раздел';
    }

    function addLink(title, href, detail) {
        const link = document.createElement('a');
        link.href = href;
        link.textContent = title;
        if (detail) {
            const hint = document.createElement('small');
            hint.textContent = detail;
            link.append(hint);
        }
        results.append(link);
    }

    function render() {
        const value = input.value.trim();
        const words = value.toLocaleLowerCase('bg').split(/\s+/);
        results.replaceChildren();
        results.scrollTop = 0;
        for (const option of options) {
            const label = (option.group + ' ' + option.title).toLocaleLowerCase('bg');
            if (words.every(word => label.includes(word))) addLink(option.title, option.href, option.group);
        }
        if (value) {
            for (const option of options) {
                if (!option.query) continue;
                const url = new URL(option.href);
                url.searchParams.set(option.query, value.replace(/^[№#]\s*(?=\d+$)/, ''));
                addLink('Търси в „' + option.title + '“', url.href);
            }
        }
        if (!results.childElementCount) results.textContent = 'Няма намерен раздел.';
    }

    function open() {
        input.value = '';
        render();
        dialog.showModal();
        input.focus();
    }

    opener.hidden = false;
    opener.addEventListener('click', open);
    input.addEventListener('input', render);
    document.addEventListener('keydown', event => {
        if (event.defaultPrevented || event.isComposing || event.altKey || !(event.ctrlKey || event.metaKey)) return;
        if (event.code !== 'KeyK' && event.key.toLowerCase() !== 'k') return;
        if (document.querySelector('dialog[open], .modal.show, .offcanvas-lg.show')) return;
        event.preventDefault();
        open();
    });
    dialog.addEventListener('keydown', event => {
        if (event.isComposing) return;
        if (event.target === input && event.key === 'Enter') {
            event.preventDefault();
            results.firstElementChild?.click();
        } else if (event.key === 'ArrowDown' || event.key === 'ArrowUp') {
            const items = [input, ...results.children];
            const index = items.indexOf(event.target);
            if (index < 0) return;
            event.preventDefault();
            items[(index + (event.key === 'ArrowDown' ? 1 : -1) + items.length) % items.length].focus();
        }
    });
})();
