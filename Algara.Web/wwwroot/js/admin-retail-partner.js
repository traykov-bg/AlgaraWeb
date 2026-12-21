(function initRetail(event) {
    if (!event) document.addEventListener('admin:registers-updated', initRetail);
    else if (event.detail !== 'retail') return;
    const form = document.querySelector('[data-retail-partner]');
    if (!form) return;
    const field = form.querySelector('[data-retail-code]');
    const list = form.querySelector('#retail-results');
    const status = form.querySelector('[data-retail-status]');
    let pending;
    let timer;
    function close() {
        clearTimeout(timer);
        pending?.abort();
        list.replaceChildren();
        list.hidden = true;
        status.textContent = '';
    }
    function option(row) {
        const button = document.createElement('button');
        button.type = 'button';
        button.className = 'list-group-item list-group-item-action';
        button.textContent = row.code + ' · ' + row.name;
        button.addEventListener('click', () => {
            close();
            field.value = row.code;
            status.textContent = button.textContent;
            field.focus();
        });
        return button;
    }
    async function lookup(term) {
        pending = new AbortController();
        const signal = pending.signal;
        try {
            const response = await fetch(form.dataset.searchUrl + '?q=' + encodeURIComponent(term), {
                signal, headers: { Accept: 'application/json' }
            });
            if (!response.ok) throw new Error();
            const rows = await response.json();
            if (signal.aborted || term !== field.value.trim()) return;
            list.replaceChildren(...rows.map(option));
            list.hidden = rows.length === 0;
            status.textContent = rows.length ? form.dataset.count + ' ' + rows.length : form.dataset.empty;
        } catch {
            if (!signal.aborted) status.textContent = form.dataset.error;
        }
    }
    field.addEventListener('input', () => {
        close();
        const term = field.value.trim();
        if (term.length >= 2) timer = setTimeout(() => lookup(term), 220);
    });
    form.addEventListener('keydown', event => {
        if (event.key === 'Escape' && (!list.hidden || event.target === field)) {
            event.preventDefault();
            close();
            field.focus();
            return;
        }
        if (list.hidden || !['ArrowUp', 'ArrowDown'].includes(event.key)) return;
        const down = event.key === 'ArrowDown';
        if (event.target === field) {
            event.preventDefault();
            (down ? list.firstElementChild : list.lastElementChild).focus();
        } else if (list.contains(event.target)) {
            event.preventDefault();
            const next = down ? event.target.nextElementSibling : event.target.previousElementSibling;
            (next ?? field).focus();
        }
    });
})();
