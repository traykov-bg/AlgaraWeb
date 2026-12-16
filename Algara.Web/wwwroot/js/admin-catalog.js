(() => {
    'use strict';

    const filters = document.querySelector('[data-product-filters]');
    if (filters) {
        const label = filters.querySelector('[data-choose-cats]');
        const sync = () => {
            const checked = Array.from(filters.querySelectorAll('[data-choose-cat]:checked'));
            filters.elements.cats.value = checked.map(input => input.value).join(',');
            const names = checked.map(input => input.closest('label').textContent.trim());
            label.textContent = names.length > 1 ? `Категории · ${names.length}` : names[0] || 'Всички категории';
            label.title = names.join(', ');
        };
        filters.addEventListener('change', sync);
        sync();
    }

    const filter = document.querySelector('[data-ac-filter]');
    if (filter) {
        const results = document.querySelector('[data-ac-results]');
        let timer, request;
        const refresh = async () => {
            const task = request = new AbortController();
            const url = new URL(filter.action);
            url.search = new URLSearchParams(new FormData(filter));
            results.setAttribute('aria-busy', 'true');
            try {
                const response = await fetch(url, { signal: task.signal, cache: 'no-store', mode: 'same-origin' });
                if (!response.ok || response.redirected) throw Error();
                const doc = new DOMParser().parseFromString(await response.text(), 'text/html');
                if (task.signal.aborted) return;
                const updated = doc.querySelector('[data-ac-results]');
                if (!updated) throw Error();
                results.replaceChildren(...updated.childNodes);
                // The new-color shortcut follows the current fabric filter.
                const shortcut = document.querySelector('.ac-actions [data-admin-open]');
                const link = doc.querySelector('.ac-actions [data-admin-open]');
                if (shortcut && link) shortcut.href = link.href;
                history.replaceState(history.state, '', url);
            } catch {
                if (!task.signal.aborted) {
                    // Keep the original GET form usable on a network or session error.
                    filter.classList.remove('ac-live');
                    filter.removeEventListener('input', queue);
                    filter.removeEventListener('change', queue);
                }
            } finally {
                if (request === task) results.removeAttribute('aria-busy');
            }
        };
        const queue = event => {
            if (event.isComposing || (event.type === 'input' && event.target.matches('select, [type=checkbox]'))) return;
            clearTimeout(timer);
            request?.abort();
            timer = setTimeout(refresh, event.type === 'input' ? 320 : 0);
        };
        filter.classList.add('ac-live');
        filter.addEventListener('input', queue);
        filter.addEventListener('change', queue);
    }

    const promos = document.querySelector('[data-promo-filters]');
    if (promos) {
        document.querySelectorAll('[data-slide-preview]').forEach(button => button.addEventListener('click', () => {
            button.closest('.ac-slide-actions').previousElementSibling.querySelector('summary').click();
        }));
        const input = promos.querySelector('input');
        const status = promos.querySelector('select');
        const lines = document.querySelectorAll('[data-promo-line]');
        const update = () => {
            const query = input.value.trim().toLocaleLowerCase('bg');
            let count = 0;
            lines.forEach(line => {
                line.hidden = (status.value && line.dataset.promoLine !== status.value) ||
                    !line.textContent.toLocaleLowerCase('bg').includes(query);
                if (!line.hidden) count++;
            });
            document.querySelector('[data-promo-count]').textContent = String(count);
            document.querySelector('[data-promo-empty]').hidden = count > 0;
        };
        input.addEventListener('input', update);
        status.addEventListener('change', update);
        promos.querySelector('button').addEventListener('click', () => { input.value = ''; status.value = ''; update(); });
    }

    document.addEventListener?.('admin:editor', event => initEditors(event.detail.signal));
    initEditors();
    function initEditors(signal) {
        const tone = document.querySelector('[data-tone]');
        if (tone) {
            const input = tone.querySelector('input');
            const update = () => {
                tone.querySelector('.ac-patch').style.backgroundColor = input.value;
                tone.querySelector('output').textContent = input.value.toUpperCase();
            };
            input.addEventListener('input', update);
            update();
        }
        document.querySelectorAll('details:has(.input-validation-error, .field-validation-error)').forEach(section => {
            section.open = true;
        });
        const tabs = document.querySelector('[data-product-tabs]');
        if (tabs) {
            const buttons = Array.from(tabs.querySelectorAll('button'));
            const form = tabs.closest('form');
            const kind = form.querySelector('[data-product-kind]');
            const panes = buttons.map(button => document.getElementById(button.getAttribute('aria-controls')));
            const activate = index => {
                buttons.forEach((button, i) => {
                    button.setAttribute('aria-selected', String(i === index));
                    button.tabIndex = i === index ? 0 : -1;
                    panes[i].hidden = i !== index;
                });
            };
            const reveal = field => {
                const index = panes.findIndex(pane => pane.contains(field));
                if (index >= 0 && !buttons[index].hidden) {
                    activate(index);
                    const details = field.closest('details');
                    if (details) details.open = true;
                }
            };
            const syncKind = () => {
                buttons.forEach((button, i) => { button.hidden = i > 0 && kind.checked; });
                activate(0);
            };
            tabs.setAttribute('role', 'tablist');
            tabs.hidden = false;
            buttons.forEach((button, i) => {
                button.id = panes[i].id + '-tab';
                button.setAttribute('role', 'tab');
                panes[i].setAttribute('role', 'tabpanel');
                panes[i].setAttribute('aria-labelledby', button.id);
                button.addEventListener('click', () => {
                    activate(i);
                    const dialog = tabs.closest('dialog');
                    if (dialog) dialog.scrollTop = 0;
                });
                button.addEventListener('keydown', event => {
                    const last = kind.checked ? 0 : buttons.length - 1;
                    const keys = { ArrowRight: i === last ? 0 : i + 1, ArrowLeft: i ? i - 1 : last, Home: 0, End: last };
                    if (!Object.hasOwn(keys, event.key)) return;
                    event.preventDefault();
                    buttons[keys[event.key]].click();
                    buttons[keys[event.key]].focus();
                });
            });
            kind.addEventListener('change', syncKind);
            syncKind();
            const error = form.querySelector('.input-validation-error, .field-validation-error');
            if (error) reveal(error);
            let invalid = false;
            form.addEventListener('invalid', event => {
                if (invalid) return;
                invalid = true;
                reveal(event.target);
                queueMicrotask(() => { invalid = false; });
            }, true);
        }

        const group = document.querySelector('[data-subcategories]');
        if (group) {
            const list = group.querySelector('[data-sub-list]');
            const add = group.querySelector('[data-add-sub]');
            let next = list.childElementCount;
            add?.addEventListener('click', () => {
                const row = group.querySelector('template').content.firstElementChild.cloneNode(true);
                const key = String(next++);
                row.querySelector('[name="SubCategories.Index"]').value = key;
                row.querySelectorAll('[name]').forEach(field => { field.name = field.name.replace('KEY', key); });
                row.querySelector('[data-remove-sub]').addEventListener('click', () => { row.remove(); add.focus(); });
                list.appendChild(row);
                row.querySelector('.form-control').focus();
            });
            list.addEventListener('change', event => {
                if (event.target.type !== 'checkbox') return;
                const name = event.target.closest('[data-sub-row]').querySelector('.form-control');
                name.readOnly = event.target.checked;
                name.required = !event.target.checked;
            });
        }

        document.querySelectorAll('[data-photo-editor]').forEach(editor => {
            const remove = editor.querySelector('[type=checkbox]');
            const input = editor.querySelector('[type=file]');
            const clear = editor.querySelector('[data-photo-clear]');
            const image = editor.querySelector('img');
            let preview = null;
            signal?.addEventListener('abort', () => { if (preview) URL.revokeObjectURL(preview); });
            const show = () => {
                if (preview) URL.revokeObjectURL(preview);
                const file = input.files[0];
                const valid = !file || (file.size > 0 && file.size <= 5 * 1024 * 1024 && /^image\/(jpeg|png|webp)$/.test(file.type));
                input.setCustomValidity(valid ? '' : 'Изберете JPEG, PNG или WebP до 5 MB.');
                if (!valid) input.reportValidity();
                preview = file && valid ? URL.createObjectURL(file) : null;
                const url = preview || (!remove?.checked && image.dataset.current);
                image.hidden = !url;
                if (url) image.src = url;
                else image.removeAttribute('src');
                clear.hidden = !file;
            };
            input.addEventListener('change', () => {
                if (remove && input.files.length) remove.checked = false;
                show();
            });
            remove?.addEventListener('change', () => { if (remove.checked) input.value = ''; show(); });
            clear.addEventListener('click', () => { input.value = ''; show(); input.focus(); });
        });

        const hero = document.querySelector('[data-hero-editor]');
        if (hero) {
            const input = hero.elements.ImageFile;
            const url = hero.elements.ImageUrl;
            const preview = hero.querySelector('[data-hero-preview]');
            const image = preview.querySelector('img');
            const clear = hero.querySelector('[data-hero-clear]');
            const details = hero.querySelector('[data-hero-images]');
            const results = hero.querySelector('[data-hero-results]');
            const query = hero.querySelector('[data-hero-query]');
            const target = preview.querySelector('[data-hero-text="ButtonText"]');
            const sizes = hero.querySelectorAll('[data-hero-size]');
            let blob = null;
            const safeUrl = raw => {
                const value = (raw || '').trim().replace(/^~\//, '/');
                if (!value || value.startsWith('//') || /[\\\u0000-\u001f]/.test(value)) return '';
                try {
                    const parsed = new URL(value, location.origin);
                    return /^https?:$/.test(parsed.protocol) && !parsed.username && !parsed.password ? parsed.href : '';
                } catch { return ''; }
            };
            const refresh = () => {
                const [heading, ...lines] = hero.elements.Title.value.split('\n');
                preview.querySelector('[data-hero-heading]').textContent = heading || 'Заглавие';
                preview.querySelector('[data-hero-accent]').textContent = lines.join(' ');
                preview.querySelectorAll('[data-hero-text]').forEach(label => {
                    label.textContent = hero.elements[label.dataset.heroText].value;
                });
                const link = safeUrl(hero.elements.ButtonUrl.value);
                if (link) target.href = link;
                else target.removeAttribute('href');
                const source = blob || safeUrl(url.value);
                image.hidden = !source;
                if (source && image.src !== source) image.src = source;
                if (!source) image.removeAttribute('src');
            };
            const choose = () => {
                if (blob) URL.revokeObjectURL(blob);
                const file = input.files[0];
                const valid = !file || (file.size > 0 && file.size <= 5 * 1024 * 1024 && /^image\/(jpeg|png|webp)$/.test(file.type));
                input.setCustomValidity(valid ? '' : 'Изберете JPEG, PNG или WebP до 5 MB.');
                if (!valid) input.reportValidity();
                blob = file && valid ? URL.createObjectURL(file) : null;
                url.readOnly = !!file;
                clear.hidden = !file;
                refresh();
            };
            input.addEventListener('change', choose);
            clear.addEventListener('click', () => { input.value = ''; choose(); input.focus(); });
            hero.addEventListener('input', refresh);
            sizes.forEach(button => button.addEventListener('click', () => {
                sizes.forEach(item => item.setAttribute('aria-pressed', String(item === button)));
                preview.classList.toggle('ac-mobile', button.dataset.heroSize === 'mobile');
            }));
            hero.querySelectorAll('[data-hero-route]').forEach(item => item.addEventListener('click', event => {
                event.preventDefault();
                hero.elements.ButtonUrl.value = item.dataset.heroRoute;
                refresh();
            }));
            let pending, timer;
            signal?.addEventListener('abort', () => {
                clearTimeout(timer);
                pending?.abort();
                if (blob) URL.revokeObjectURL(blob);
            });
            const loadImages = async () => {
                pending?.abort();
                const request = pending = new AbortController();
                results.textContent = 'Зареждане…';
                try {
                    const endpoint = new URL(details.dataset.heroImages, location.href);
                    endpoint.searchParams.set('search', query.value);
                    const response = await fetch(endpoint, { signal: request.signal });
                    if (!response.ok) throw Error();
                    const data = await response.json();
                    if (request.signal.aborted) return;
                    results.textContent = data.length ? '' : 'Няма съвпадения.';
                    data.forEach(item => {
                        const button = document.createElement('button');
                        button.type = 'button';
                        button.className = 'btn btn-outline-secondary';
                        const thumb = document.createElement('img');
                        thumb.alt = '';
                        thumb.src = safeUrl(item.url);
                        thumb.loading = 'lazy';
                        button.append(thumb, item.name + ' · ' + item.sku);
                        button.addEventListener('click', () => {
                            input.value = '';
                            url.value = item.url;
                            details.open = false;
                            choose();
                            url.focus();
                        });
                        results.append(button);
                    });
                } catch (error) {
                    if (error.name !== 'AbortError') results.textContent = 'Неуспешно зареждане. Опитайте отново.';
                }
            };
            details.addEventListener('toggle', () => { if (details.open) loadImages(); });
            query.addEventListener('input', () => {
                clearTimeout(timer);
                timer = setTimeout(loadImages, 250);
            });
            query.addEventListener('keydown', event => {
                if (event.key === 'Enter') { event.preventDefault(); clearTimeout(timer); loadImages(); }
            });
            refresh();
        }

        const promo = document.querySelector('[data-overlaps]');
        if (promo) {
            const form = promo.closest('form');
            const rows = promo.querySelector('#promoTable tbody');
            const start = promo.querySelector('#startDate');
            const end = promo.querySelector('#endDate');
            const status = promo.querySelector('[data-promo-status]');
            const select = promo.querySelector('#checkAll');
            const syncSelection = () => {
                const visible = Array.from(rows.querySelectorAll('.promo-row:not(.d-none) .row-include'));
                const selected = visible.filter(field => field.checked).length;
                select.checked = selected > 0 && selected === visible.length;
                select.indeterminate = selected > 0 && selected < visible.length;
                promo.querySelector('#selectedCount').textContent = selected + ' избрани';
                promo.querySelectorAll('#bulkApply, #bulkRefresh, #bulkReset').forEach(button => { button.disabled = !selected; });
            };
            let current;
            const overlaps = async () => {
                current?.abort();
                const request = current = new AbortController();
                const entries = Array.from(rows.querySelectorAll('.promo-row'));
                entries.forEach(row => { row.querySelector('[data-row-overlap]').textContent = ''; });
                status.textContent = '';
                end.min = start.value;
                if (start.value && end.value && start.value > end.value) {
                    status.textContent = 'Крайната дата не може да предхожда началната.';
                    return;
                }
                if (!start.value || !end.value || !entries.length) return;
                const body = new URLSearchParams({
                    promotionN: form.elements.N.value,
                    startDate: start.value, endDate: end.value,
                    __RequestVerificationToken: form.elements.__RequestVerificationToken.value
                });
                entries.forEach(row => body.append('productNs', row.dataset.productN));
                try {
                    const response = await fetch(promo.dataset.overlaps, { method: 'POST', body, signal: request.signal });
                    if (!response.ok) throw Error();
                    const data = await response.json();
                    if (request.signal.aborted) return;
                    entries.forEach(row => {
                        const name = data[row.dataset.productN];
                        if (name) row.querySelector('[data-row-overlap]').textContent = `Участва в „${name}“ през избрания период.`;
                    });
                    if (Object.keys(data).length) status.textContent = 'Има продукти с друга активна промоция. Проверете отбелязаните редове или променете периода.';
                } catch (error) {
                    if (error.name !== 'AbortError') status.textContent = 'Периодите ще бъдат проверени при запис.';
                }
            };
            const activate = () => {
                syncSelection();
                end.min = start.value;
                if (!rows.childElementCount) promo.querySelector('#openPromoPicker').click();
            };
            if (document.readyState === 'loading' || document.readyState === 'interactive') {
                document.addEventListener('DOMContentLoaded', activate, { once: true });
            } else activate();
            rows.addEventListener('change', syncSelection);
            select.addEventListener('change', syncSelection);
            promo.querySelector('#productSearch').addEventListener('input', () => queueMicrotask(syncSelection));
            const observer = new MutationObserver(() => { syncSelection(); overlaps(); });
            observer.observe(rows, { childList: true });
            signal?.addEventListener('abort', () => { observer.disconnect(); current?.abort(); });
            start.addEventListener('change', overlaps);
            end.addEventListener('change', overlaps);
        }
    }
})();
