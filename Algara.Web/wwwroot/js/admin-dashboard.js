(() => {
    const tabs = document.querySelectorAll('[data-queue]');
    const search = document.querySelector('[data-desk-search]');
    const opener = document.querySelector('.admin-find');
    if (search && opener && !opener.hidden) {
        search.hidden = false;
        search.addEventListener('click', () => opener.click());
    }
    for (const tab of tabs) {
        tab.addEventListener('click', event => {
            if (event.ctrlKey || event.metaKey || event.shiftKey || event.altKey || event.button !== 0) return;
            event.preventDefault();
            for (const other of tabs) {
                if (other === tab) other.setAttribute('aria-current', 'true');
                else other.removeAttribute('aria-current');
                document.getElementById(other.getAttribute('aria-controls')).hidden = other !== tab;
            }
            for (const link of document.querySelectorAll('[data-desk-date][href]')) {
                const url = new URL(link.href);
                url.searchParams.set('queue', tab.dataset.queue);
                link.href = url.href;
            }
            history.replaceState(history.state, '', tab.href);
        });
    }
})();
