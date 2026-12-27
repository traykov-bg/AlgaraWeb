(() => {
    'use strict';

    // Capture original prices in millionths and discounts in basis points. A change of
    // display currency basis never edits the amount behind a row.
    const scaled = (value, places = 6) => {
        const match = /^(\d+)(?:[.,](\d+))?$/.exec(String(value).trim());
        if (!match || match[1].length > 12 || (match[2]?.length ?? 0) > places) return null;
        return BigInt(match[1] + (match[2] ?? '').padEnd(places, '0'));
    };
    const round = (n, denominator) => (n + denominator / 2n) / denominator;
    const money = cents => (cents < 0n ? '−' : '') +
        ((cents < 0n ? -cents : cents) / 100n).toLocaleString('bg-BG') + ',' +
        String((cents < 0n ? -cents : cents) % 100n).padStart(2, '0') + ' €';
    const convert = (original, gross, showGross) => {
        const micros = scaled(original);
        if (micros == null || gross === showGross) return original;
        const cents = round(micros * (gross ? 5n : 6n), gross ? 60000n : 50000n);
        return (cents / 100n) + ',' + String(cents % 100n).padStart(2, '0');
    };
    function deliveryAmounts(lines) {
        const values = lines.map(x => x.micros * BigInt(x.qty) * (10000n - x.discount) * (x.gross ? 5n : 6n));
        const total = values.reduce((a, b) => a + b, 0n);
        const net = round(total, 600000000n), gross = round(total, 500000000n);
        const byLine = values.map(x => x / 500000000n);
        const extra = Number(gross - byLine.reduce((a, b) => a + b, 0n));
        values.map((value, i) => ({ i, rest: Number(value % 500000000n) }))
            .sort((a, b) => b.rest - a.rest).slice(0, extra).forEach(({ i }) => byLine[i]++);
        return { gross, net, vat: gross - net, byLine };
    }
    function transferAmounts(from, to, qty, price) {
        const average = from.quantity ? round(from.value, BigInt(from.quantity)) : 0n;
        const revised = price != null && price !== average;
        const cost = from.quantity ? round(from.value * BigInt(qty), BigInt(from.quantity)) : 0n;
        const value = revised ? price * BigInt(qty) : cost;
        const target = round(to.value + value, BigInt(Math.max(1, to.quantity + qty)));
        return { value, difference: value - cost, target };
    }

    const articleKey = item => item.productN + '/' + (item.variantN ?? '-');

    // Keep an editable count and a versioned book balance independently. A later
    // refresh may change the balance, but may never silently replace a human count.
    function inventoryRow(product, storeN, previous, draft) {
        const balance = product.stores.find(b => b.storeN === storeN) ??
            { quantity: 0, reserved: 0, value: 0, version: null };
        const before = previous?.balance.version ?? draft?.version ?? null;
        const changed = (previous || draft) && (before || null) !== (balance.version || null);
        const manual = !!previous?.manual || !!draft;
        return {
            product, balance, manual,
            quantity: String(previous?.manual ? previous.quantity : draft?.quantity ?? balance.quantity),
            price: previous?.price ?? (draft?.unitPrice == null ? '' : String(draft.unitPrice).replace('.', ',')),
            review: !!previous?.review || !!(manual && changed),
            key: articleKey(product),
            terms: [product.name, product.sku, product.variant].filter(Boolean).join(' ').toLowerCase()
        };
    }

    function inventoryIssue(row, canPrice = true) {
        if (row.product.missing) return 'Липсва артикул. Обновете списъка или премахнете реда.';
        if (row.review) return 'Наличността е променена. Проверете преброените бройки.';
        if (!/^\d+$/.test(row.quantity) || Number(row.quantity) > 1000000)
            return 'Въведете цяло число от 0 до 1 000 000.';
        if (Number(row.quantity) < row.balance.reserved) return 'Бройките са по-малко от запазените.';
        if (Number(row.quantity) > row.balance.quantity) {
            if (!canPrice && !row.balance.quantity)
                return 'Нова наличност може да се заведе от служител с право за складова себестойност.';
            if (!row.price && !row.balance.quantity) return 'Въведете единична себестойност.';
            const price = scaled(row.price);
            if (row.price && (price == null || price < 10000n || price > 999999990000n))
                return 'Въведете цена от 0,01 до 999 999,99 € с до шест знака след запетаята.';
        }
        return '';
    }

    function inventoryTotals(rows, canPrice = true) {
        const totals = { count: 0, invalid: 0, inbound: 0, outbound: 0, added: 0, removed: 0 };
        for (const row of rows) {
            totals.count++;
            if (inventoryIssue(row, canPrice)) { totals.invalid++; continue; }
            const delta = Number(row.quantity) - row.balance.quantity;
            if (delta > 0) { totals.inbound++; totals.added += delta; }
            if (delta < 0) { totals.outbound++; totals.removed -= delta; }
        }
        return totals;
    }

    function inventoryInput(row) {
        const quantity = Number(row.quantity);
        return {
            productN: row.product.productN, variantN: row.product.variantN ?? null, quantity,
            unitPrice: row.price && quantity > row.balance.quantity ? Number(row.price.replace(',', '.')) : null,
            version: row.balance.version || null
        };
    }

    if (typeof module !== 'undefined' && module.exports) {
        module.exports = { scaled, convert, money, deliveryAmounts, transferAmounts,
            inventoryRow, inventoryIssue, inventoryTotals, inventoryInput };
        return;
    }

    function picker(box, { min, reset, choose, label, filter, empty }) {
        const search = box.querySelector('input[type="search"]');
        const result = box.querySelector('.wh-options');
        const status = box.querySelector('[role=status]');
        // As in the partner directory, let SQL finish. Invalidate older replies
        // immediately, even during the delay before the next search starts.
        let revision = 0, timer;
        function close() {
            revision++;
            clearTimeout(timer);
            result.hidden = true;
            result.replaceChildren();
            status.textContent = '';
        }
        async function lookup(q, current) {
            const isCurrent = () => current === revision && search.value.trim() === q;
            if (!isCurrent()) return;
            try {
                const response = await fetch(box.dataset.url + '?q=' + encodeURIComponent(q), {
                    headers: { Accept: 'application/json' }
                });
                if (!response.ok) throw new Error();
                const data = await response.json();
                if (!isCurrent()) return;
                const rows = filter ? data.filter(filter) : data;
                result.replaceChildren(...rows.map(item => {
                    const option = document.createElement('button');
                    option.type = 'button';
                    option.textContent = label(item);
                    option.addEventListener('click', () => {
                        close();
                        search.setCustomValidity('');
                        choose(item, search, status);
                    });
                    return option;
                }));
                result.hidden = !rows.length;
                status.textContent = rows.length ? 'Намерени · ' + rows.length : empty;
            } catch {
                if (isCurrent()) status.textContent = 'Грешка при търсене. Опитайте отново.';
            }
        }
        search.addEventListener('input', () => {
            close();
            const q = search.value.trim();
            reset(search, q);
            const current = revision;
            if (q.length >= min) timer = setTimeout(() => lookup(q, current), 200);
        });
        box.addEventListener('keydown', e => {
            if (e.target === search && e.key === 'Enter') e.preventDefault();
            if (e.key === 'Escape') {
                close();
                search.focus();
                return;
            }
            if (result.hidden) return;
            if (!['ArrowDown', 'ArrowUp'].includes(e.key)) return;
            e.preventDefault();
            const down = e.key === 'ArrowDown';
            const next = e.target === search ? (down ? result.firstElementChild : result.lastElementChild)
                : down ? e.target.nextElementSibling : e.target.previousElementSibling;
            (next ?? search).focus();
        });
        box.addEventListener('focusout', e => {
            if (!box.contains(e.relatedTarget)) close();
        });
        result.addEventListener('mousedown', e => e.preventDefault());
    }

    const form = document.querySelector('[data-wh-post]');
    const basis = form?.querySelector('#wh-basis');
    const initial = form ? JSON.parse(form.querySelector('[data-wh-initial]').textContent) : null;
    const lines = [];
    let manualBasis = !!initial?.lines.length;
    const supplier = document.querySelector('[data-wh-supplier]');
    if (supplier) {
        const id = supplier.querySelector('[name=PartnerN]');
        picker(supplier, {
            min: 2, empty: 'Няма активен доставчик. Проверете в „Контрагенти“.',
            label: item => [item.name, item.eik, item.code].filter(Boolean).join(' · '),
            reset: (field, q) => {
                id.value = '';
                field.setCustomValidity(q ? 'Изберете доставчик от списъка.' : '');
            },
            choose: (item, field) => {
                id.value = item.n;
                field.value = item.name + ' · ' + item.code;
                if (basis && !manualBasis && lines.every(l => !l.price.value)) {
                    basis.value = String(item.gross);
                    redraw();
                }
            }
        });
    }
    if (!form) return;
    const op = form.dataset.operation;
    const canCost = form.dataset.cost !== 'false';
    const hasCost = balance => canCost && balance.value != null;
    const single = ['scrap', 'transfer'].includes(op);
    const store = form.querySelector('#wh-store');
    const destination = form.querySelector('#wh-destination');
    const note = form.querySelector('#wh-note');
    const requiredNote = note.required;
    const search = form.querySelector('#wh-find');
    const submit = form.querySelector('[type=submit]');
    const preview = form.querySelector('[data-wh-preview]');
    const empty = form.querySelector('[data-wh-empty]');
    const template = form.querySelector('[data-wh-template]');
    const showGross = () => basis?.value === 'true';
    const selected = (product, field) => product.stores.find(b => b.storeN === Number(field?.value)) ??
        { quantity: 0, reserved: 0, value: 0, version: '' };
    const stockAmount = b => ({ quantity: b.quantity, value: BigInt(Math.round(b.value * 1e6)) });
    const display = micros => money(round(micros, 10000n));
    if (op === 'inventory') {
        inventoryEditor();
        return;
    }

    // The full count lives in the map. Only one page of editable rows is in the DOM.
    function inventoryEditor() {
        const load = form.querySelector('[data-wh-load-stock]');
        const status = form.querySelector('[data-wh-load-status]');
        const filter = form.querySelector('[data-wh-filter]');
        const payload = form.querySelector('[name="InventoryLines"]');
        const container = form.querySelector('[data-wh-lines]');
        const rows = new Map();
        const pageSize = 50;
        let storeKey = store.value;
        let page = 1;
        let pending;
        let showingIssues = false;

        function button(label, action) {
            const b = document.createElement('button');
            b.type = 'button';
            b.textContent = label;
            b.className = 'btn btn-outline-primary';
            b.addEventListener('click', action);
            return b;
        }

        function pager() {
            const controls = document.createElement('div');
            controls.className = 'wh-count-controls';
            const range = document.createElement('span');
            const previous = button('Предишни', () => { page--; render(null, true); });
            const next = button('Следващи', () => { page++; render(null, true); });
            controls.append(range, previous, next);
            return { controls, range, previous, next };
        }
        const top = pager(), bottom = pager();
        const issues = button('За проверка', () => {
            filter.value = '';
            showingIssues = !showingIssues;
            page = 1;
            render();
        });
        top.controls.append(issues);
        container.before(top.controls);
        container.after(bottom.controls);

        function summary() {
            const t = inventoryTotals(rows.values(), canCost);
            const any = t.inbound + t.outbound > 0;
            const parts = [
                'Общо редове · ' + t.count,
                'Излишък · ' + t.inbound + ' реда (+' + t.added + ' бр.)',
                'Липса · ' + t.outbound + ' реда (−' + t.removed + ' бр.)'
            ];
            if (t.invalid) parts.push('За проверка · ' + t.invalid);
            if (t.inbound && t.outbound) parts.push('Разликите ще се запишат в един документ.');
            else if (!any && !t.invalid) parts.push('Няма разлики за записване.');
            preview.textContent = parts.join('   •   ');
            preview.hidden = top.controls.hidden = !rows.size;
            issues.hidden = !t.invalid && !showingIssues;
            issues.textContent = showingIssues ? 'Всички редове' : 'За проверка (' + t.invalid + ')';
            submit.disabled = !!pending || !any || !!t.invalid || !storeKey || store.value !== storeKey;
            filter.disabled = !rows.size;
            load.disabled = !storeKey || !!pending;
            search.disabled = !storeKey;
        }

        function line(row) {
            const element = template.content.firstElementChild.cloneNode(true);
            const quantity = element.querySelector('[data-key="Quantity"]');
            const price = element.querySelector('[data-price]');
            const total = element.querySelector('[data-total]');
            const info = element.querySelector('[data-available]');
            const problem = document.createElement('small');
            const acknowledge = element.querySelector('[data-replace]');
            const balance = row.balance;
            quantity.value = row.quantity;
            if (price) price.value = row.price;
            element.querySelector('[data-name]').textContent = row.product.name;
            element.querySelector('[data-sku]').textContent = [row.product.sku, row.product.variant].filter(Boolean).join(' · ');
            info.textContent = 'По отчет ' + balance.quantity + ' · Запазени ' + balance.reserved +
                (balance.quantity && hasCost(balance) ? ' · Средно ' + display(round(stockAmount(balance).value, BigInt(balance.quantity))) : '');
            problem.className = 'wh-count-error';
            info.after(problem);
            acknowledge.textContent = 'Потвърди преброените бройки';
            function update() {
                const delta = Number(row.quantity) - balance.quantity;
                if (price) {
                    price.disabled = !row.quantity || delta <= 0;
                    price.required = delta > 0 && !balance.quantity;
                }
                const error = inventoryIssue(row, canCost);
                problem.hidden = !error;
                problem.textContent = error;
                acknowledge.hidden = !row.review || !!row.product.missing;
                if (error) {
                    total.textContent = 'За проверка';
                    total.className = 'wh-negative';
                    return;
                }
                total.textContent = delta === 0 ? 'Без промяна' : (delta > 0 ? '+' : '') + delta + ' бр.';
                if (delta && hasCost(balance)) {
                    const stock = stockAmount(balance);
                    const value = delta > 0
                        ? (scaled(row.price) ?? round(stock.value, BigInt(balance.quantity))) * BigInt(delta)
                        : transferAmounts(stock, { quantity: 0, value: 0n }, -delta, null).value;
                    total.textContent += ' · ' + display(value);
                }
                total.className = delta > 0 ? 'wh-positive' : delta < 0 ? 'wh-negative' : '';
            }
            acknowledge.addEventListener('click', () => {
                row.review = false;
                update();
                summary();
                quantity.focus();
            });
            quantity.addEventListener('input', () => {
                row.manual = true;
                row.quantity = quantity.value;
                row.review = false;
                update();
                summary();
            });
            price?.addEventListener('input', () => {
                row.manual = true;
                row.price = price.value;
                update();
                summary();
            });
            element.querySelector('[data-remove]').addEventListener('click', () => {
                rows.delete(row.key);
                if (!rows.size) { filter.value = ''; showingIssues = false; }
                render();
            });
            update();
            return element;
        }

        function render(focusKey, pageChanged = false) {
            const term = filter.value.trim().toLowerCase();
            const visible = [...rows.values()].filter(row => (!term || row.terms.includes(term)) &&
                (!showingIssues || inventoryIssue(row, canCost)));
            const focus = focusKey ? visible.findIndex(row => row.key === focusKey) : -1;
            const pages = Math.max(1, Math.ceil(visible.length / pageSize));
            if (focus >= 0) page = Math.floor(focus / pageSize) + 1;
            page = Math.min(Math.max(1, page), pages);
            const start = (page - 1) * pageSize;
            const block = visible.slice(start, start + pageSize).map(line);
            container.replaceChildren(...block);
            bottom.controls.hidden = pages === 1;
            for (const { previous, next, range } of [top, bottom]) {
                previous.hidden = next.hidden = pages === 1;
                previous.disabled = page === 1;
                next.disabled = page === pages;
                range.textContent = visible.length ? (start + 1) + '–' + (start + block.length) + ' от ' + visible.length : 'Няма съвпадения';
            }
            empty.hidden = !!rows.size;
            summary();
            if (focus >= 0 || (pageChanged && block.length)) {
                const input = block[focus >= 0 ? focus - start : 0].querySelector('[data-key="Quantity"]');
                input.focus();
                input.select();
            }
        }

        picker(form.querySelector('[data-wh-products]'), {
            min: 1, empty: 'Няма съвпадащи активни артикули.',
            label: p => [p.sku, p.name, p.variant].filter(Boolean).join(' · '),
            reset: (field, q) => field.setCustomValidity(q ? 'Изберете артикул или изчистете търсенето.' : ''),
            choose: (product, field) => {
                field.value = '';
                if (!storeKey || store.value !== storeKey) return;
                const key = articleKey(product);
                if (rows.has(key)) status.textContent = 'Артикулът вече е добавен. Въведеното количество е запазено.';
                else {
                    rows.set(key, inventoryRow(product, Number(storeKey)));
                    status.textContent = 'Предложено е отчетеното количество. Сверете го с преброеното.';
                }
                filter.value = '';
                showingIssues = false;
                render(key);
            }
        });
        filter.addEventListener('input', () => { page = 1; render(); });
        filter.addEventListener('keydown', e => { if (e.key === 'Enter') e.preventDefault(); });

        store.addEventListener('change', () => {
            if (store.value === storeKey) return;
            if (rows.size && !window.confirm('Смяната на склада ще изчисти въведените редове. Да сменя ли склада?')) {
                store.value = storeKey;
                return;
            }
            pending = null;
            storeKey = store.value;
            rows.clear();
            status.textContent = filter.value = search.value = payload.value = '';
            search.dispatchEvent(new Event('input'));
            showingIssues = false;
            page = 1;
            render();
        });

        load.addEventListener('click', async () => {
            if (!storeKey || store.value !== storeKey || pending) return;
            const request = pending = Symbol();
            const key = storeKey;
            status.textContent = 'Зареждане на наличностите…';
            summary();
            try {
                const response = await fetch(load.dataset.url + '?storeN=' + encodeURIComponent(key), {
                    headers: { Accept: 'application/json' }
                });
                if (!response.ok) throw new Error();
                const data = await response.json();
                if (request !== pending || key !== store.value) return;
                if (!Array.isArray(data) || data.some(p => p.stores.length !== 1 || p.stores[0].storeN !== Number(key)))
                    throw new Error();
                for (const product of data) {
                    const id = articleKey(product);
                    rows.set(id, inventoryRow(product, Number(key), rows.get(id)));
                }
                status.textContent = data.length
                    ? 'Заредени от склада · ' + data.length + '. Предложени са отчетените количества. Ръчно въведените бройки се запазват.'
                    : 'Няма артикули с движения в този склад. Добавете от каталога.';
                filter.value = '';
                showingIssues = false;
                page = 1;
            } catch {
                if (request === pending)
                    status.textContent = 'Наличностите не се заредиха. Проверете избрания склад и опитайте отново.';
            } finally {
                if (request === pending) {
                    pending = null;
                    render();
                }
            }
        });

        form.addEventListener('submit', event => {
            summary();
            if (submit.disabled) {
                event.preventDefault();
                payload.value = '';
                return;
            }
            payload.value = JSON.stringify([...rows.values()].map(inventoryInput));
        });

        const saved = new Map(initial.products.map(p => [articleKey(p), p]));
        for (const draft of initial.lines) {
            const key = articleKey(draft);
            const product = saved.get(key) ?? { productN: draft.productN, variantN: draft.variantN,
                name: 'Недостъпен артикул', stores: [], missing: true };
            rows.set(key, inventoryRow(product, Number(storeKey), null, draft));
        }
        render();
    }

    let replacing;
    function redraw() {
        const messages = [];
        empty.hidden = !!lines.length;
        submit.disabled = !lines.length;
        note.required = requiredNote;
        destination?.setCustomValidity(destination.value && destination.value === store.value ? 'Изберете различен склад.' : '');
        const amounts = lines.map((row, i) => {
            const { element, product, keys, price } = row;
            for (const [key, field] of Object.entries(keys)) field.name = 'Lines[' + i + '].' + key;
            const from = selected(product, store);
            keys.Version.value = from.version;
            const qty = Number(keys.Quantity.value);
            const counted = Number.isInteger(qty) && qty >= 0 && qty <= 9999 ? qty : 0;
            const micros = scaled(keys.UnitPrice?.value ?? '');
            const gross = keys.UnitPriceIncludesVat?.value === 'true';
            const discount = scaled(keys.Discount?.value ?? '0', 2);
            const available = from.quantity - from.reserved;
            let info = store.value ? 'Налични ' + from.quantity + ' · Запазени ' + from.reserved + ' · Свободни ' + available : '';
            if (store.value && from.quantity && hasCost(from)) info += ' · Средно ' + display(round(stockAmount(from).value, BigInt(from.quantity)));
            element.querySelector('[data-available]').textContent = info;
            if (price) {
                if (basis) element.querySelector('[data-price-label]').textContent = showGross() ? 'Цена с ДДС' : 'Цена без ДДС';
                price.setCustomValidity(keys.UnitPrice.value && (micros == null || micros < 10000n ||
                    micros > (gross ? 1199999990000n : 999999990000n))
                    ? 'Въведете положителна цена с до шест знака след запетаята.' : '');
            }
            keys.Discount?.setCustomValidity(discount == null || discount > 10000n
                ? 'Отстъпката трябва да е от 0 до 100% с до два знака след запетаята.' : '');
            const amount = { qty: counted, micros: micros ?? 0n, gross, discount: discount != null && discount <= 10000n ? discount : 0n };
            if (op === 'delivery') return amount;
            let value = BigInt(counted) * amount.micros;
            if (single) {
                if (store.value && counted > (keys.OrderItemN?.value ? from.reserved : available))
                    messages.push('Проверете наличността и запазените бройки в склада.');
                const to = selected(product, destination);
                if (!hasCost(from) || !hasCost(to)) {
                    element.querySelector('[data-total]').textContent = counted + ' бр.';
                    if (destination?.value && store.value && counted)
                        messages.push('В приемащия склад след прехвърлянето · ' + (to.quantity + counted) + ' бр.');
                    return amount;
                }
                const transfer = transferAmounts(stockAmount(from), stockAmount(to), counted, op === 'transfer' ? micros : null);
                value = transfer.value;
                if (destination?.value && store.value && counted) {
                    messages.push('В приемащия склад след прехвърлянето · ' + (to.quantity + counted) + ' бр. по ' + display(transfer.target));
                    if (transfer.difference !== 0n) {
                        note.required = true;
                        messages.push('Преоценка само на преместените бройки · ' +
                            (transfer.difference > 0n ? '+' : '') + money(round(transfer.difference < 0n ? -transfer.difference : transfer.difference, 10000n)
                                * (transfer.difference < 0n ? -1n : 1n)) + '. Въведете основание.');
                    }
                }
            }
            element.querySelector('[data-total]').textContent = display(value);
            return amount;
        });
        if (basis) {
            const totals = deliveryAmounts(amounts);
            for (const key of ['net', 'vat', 'gross']) form.querySelector('[data-' + key + ']').textContent = money(totals[key]);
            lines.forEach((row, index) => {
                row.element.querySelector('[data-total]').textContent = money(totals.byLine[index]);
            });
            if (amounts.some(x => x.micros && x.gross !== showGross()))
                messages.push('Преизчислената единична цена е закръглена за показване. Сумата се изчислява по първоначално въведената цена до редакцията ѝ.');
        }
        preview.hidden = !messages.length;
        preview.textContent = messages.join(' ');
    }

    function add(product, draft = {}) {
        const element = template.content.firstElementChild.cloneNode(true);
        const keys = Object.fromEntries([...element.querySelectorAll('[data-key]')].map(f => [f.dataset.key, f]));
        const price = element.querySelector('[data-price]');
        const row = { element, product, keys, price };
        keys.ProductN.value = product.productN;
        keys.VariantN.value = product.variantN ?? '';
        keys.Quantity.value = draft.quantity ?? 1;
        element.querySelector('[data-name]').textContent = product.name;
        element.querySelector('[data-sku]').textContent = [product.sku, product.variant].filter(Boolean).join(' · ');
        keys.Quantity.addEventListener('input', redraw);
        if (price) {
            keys.UnitPrice.value = draft.unitPrice == null ? '' : String(draft.unitPrice).replace('.', ',');
            keys.UnitPriceIncludesVat.value = String(draft.unitPriceIncludesVat ?? showGross());
            price.value = convert(keys.UnitPrice.value, keys.UnitPriceIncludesVat.value === 'true', showGross());
            price.addEventListener('input', () => {
                keys.UnitPrice.value = price.value;
                keys.UnitPriceIncludesVat.value = String(showGross());
                redraw();
            });
        }
        if (keys.Discount) {
            keys.Discount.value = String(draft.discount ?? 0).replace('.', ',');
            keys.Discount.addEventListener('input', redraw);
        }
        if (keys.OrderItemN) {
            const box = element.querySelector('[data-wh-order]');
            if (draft.orderItemN) {
                keys.OrderItemN.value = draft.orderItemN;
                box.querySelector('input[type=search]').value = 'Ред ' + draft.orderItemN;
            }
            picker(box, {
                min: 1, empty: 'Няма съвпадащ ред в потвърдена поръчка.',
                filter: line => line.productN === product.productN && line.variantN === product.variantN,
                label: line => '№' + line.orderN + ' · ' + (line.name || product.name) + ' · ' + line.quantity + ' бр.',
                reset: (field, q) => {
                    keys.OrderItemN.value = '';
                    field.setCustomValidity(q ? 'Изберете ред от поръчка или изчистете полето.' : '');
                    redraw();
                },
                choose: (line, field) => {
                    keys.OrderItemN.value = line.n;
                    field.value = '№' + line.orderN + ' · ред ' + line.n;
                    redraw();
                }
            });
        }
        element.querySelector('[data-remove]').addEventListener('click', () => {
            if (replacing === row) replacing = null;
            lines.splice(lines.indexOf(row), 1);
            element.remove();
            redraw();
            search.focus();
        });
        element.querySelector('[data-replace]').addEventListener('click', () => {
            replacing = row;
            search.placeholder = 'Смяна на ' + product.name;
            search.focus();
        });
        if (replacing) {
            lines[lines.indexOf(replacing)] = row;
            replacing.element.replaceWith(element);
            replacing = null;
        } else {
            lines.push(row);
            form.querySelector('[data-wh-lines]').append(element);
        }
        search.placeholder = 'Име, код, цвят или дамаска';
        return keys.Quantity;
    }

    picker(form.querySelector('[data-wh-products]'), {
        min: 1, empty: 'Няма съвпадащи активни артикули.',
        label: product => {
            const bin = selected(product, store);
            return [product.sku, product.name, product.variant,
                store.value ? (bin.quantity - bin.reserved) + ' свободни' : null].filter(Boolean).join(' · ');
        },
        reset: (field, q) => {
            if (!q) {
                replacing = null;
                field.placeholder = 'Име, код, цвят или дамаска';
            }
            field.setCustomValidity(q ? 'Изберете артикул от списъка или изчистете търсенето.' : '');
        },
        choose: (product, field, status) => {
            field.value = '';
            if (single && lines.length) replacing = lines[0];
            if (lines.length >= 100 && !replacing) {
                status.textContent = 'Един документ може да съдържа до 100 реда.';
                return;
            }
            const original = replacing?.keys;
            const quantity = add(product, original ? {
                quantity: original.Quantity.value, unitPrice: original.UnitPrice?.value,
                unitPriceIncludesVat: original.UnitPriceIncludesVat?.value === 'true', discount: original.Discount?.value
            } : {});
            redraw();
            quantity.focus();
            quantity.select();
        }
    });
    basis?.addEventListener('change', () => {
        manualBasis = true;
        lines.forEach(({ keys, price }) => {
            price.value = convert(keys.UnitPrice.value, keys.UnitPriceIncludesVat.value === 'true', showGross());
        });
        redraw();
    });
    function updateStores() {
        if (destination) {
            for (const option of destination.options) option.disabled = !!store.value && option.value === store.value;
            if (destination.value === store.value) destination.value = '';
            const targets = [...destination.options].filter(o => o.value && !o.disabled);
            if (targets.length === 1 && !destination.value) destination.value = targets[0].value;
        }
        redraw();
    }
    store.addEventListener('change', updateStores);
    destination?.addEventListener('change', redraw);
    if (basis) {
        const date = form.querySelector('#wh-date');
        const due = form.querySelector('#wh-due');
        const updateDate = () => { due.min = date.value; };
        updateDate();
        date.addEventListener('change', updateDate);
    }
    for (const draft of initial.lines) {
        const product = initial.products.find(p => p.productN === draft.productN && p.variantN === draft.variantN);
        add(product ?? {
            productN: draft.productN, variantN: draft.variantN, name: 'Недостъпен артикул · сменете го', stores: []
        }, draft);
    }
    updateStores();
})();
