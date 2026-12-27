(() => {
    'use strict';
    const root = document.querySelector('[data-sales-report]');
    if (!root) return;

    const byId = id => document.getElementById(id);
    const data = JSON.parse(byId('sales-report-data').textContent);
    const detail = byId('report-detail');
    const confirmation = byId('report-close');
    const form = confirmation?.querySelector('form');
    const submit = form?.querySelector('[type=submit]');
    const closed = Boolean(data.number);
    const canPrint = root.dataset.canPrint === '1';
    const pageSize = 10;
    const typeLabel = {
        sale: 'Стокова разписка', credit: 'Кредитна разписка', return: 'Кредитна разписка',
        deposit: 'Получено капаро', deduct: 'Приспаднато капаро', refund: 'Върнато капаро',
        prior: 'Корекция за минал период'
    };
    const kindLabel = {
        person: 'Физическо лице · лични нужди', firm: 'Фирма или неин обект', retail: 'Клиент на дребно',
        contact: 'Само име и телефон · продажба на дребно', unknown: 'Неуточнен получател'
    };
    const automatic = d => d.type === 'deduct' || d.type === 'refund' || d.type === 'prior';
    const correction = d => d.type === 'credit' || d.type === 'return';
    const allowed = new Set(data.documents.filter(d => !automatic(d) && !d.reason).map(d => d.key));
    const documents = new Map(data.documents.map(d => [d.key, d]));
    const editable = d => !closed && allowed.has(d.key) && !d.held;
    const dayOrder = (a, b) => a.day.localeCompare(b.day) || Number(automatic(a)) - Number(automatic(b))
        || a.no.localeCompare(b.no, 'bg', { numeric: true });
    const stores = [...new Set(data.documents.map(d => d.store).filter(Boolean))].sort((a, b) => a.localeCompare(b, 'bg'));
    const storageKey = JSON.stringify(['sales-report', root.dataset.actor, data.companyN, data.month]);
    const frozen = new Set(data.included);
    let selectionReset = false;
    const omitted = restoreOmissions();
    const state = { tab: 'docs', page: 1, paper: 'main', appendix: false };
    const trail = [];

    // Keep only source identifiers. A changed month requires a fresh review, even if its total is unchanged.
    function restoreOmissions() {
        let keys = data.omitted;
        try {
            if (closed) sessionStorage.removeItem(storageKey);
            else if (!keys.length && root.dataset.error !== '1' && data.version) {
                const saved = JSON.parse(sessionStorage.getItem(storageKey));
                if (Array.isArray(saved?.keys) && saved.keys.length) {
                    if (saved.version === data.version) keys = saved.keys;
                    else selectionReset = true;
                }
            }
        } catch { /* Storage can be disabled. Selection still works on this page. */ }
        return new Set(keys.filter(key => allowed.has(key)));
    }

    function saveOmissions() {
        try {
            if (!omitted.size) sessionStorage.removeItem(storageKey);
            else sessionStorage.setItem(storageKey, JSON.stringify({ version: data.version, keys: [...omitted] }));
        } catch { /* Never block a report on browser storage. */ }
    }

    // All values are signed cents supplied by the server, including per-line VAT and advance deductions.
    const sum = (rows, field) => rows.reduce((amount, row) => amount + row[field], 0);
    const totals = rows => ({ net: sum(rows, 'net'), vat: sum(rows, 'vat'), gross: sum(rows, 'gross') });
    const amountFor = type => sum(report.rows.filter(d => d.type === type), 'gross');
    function project() {
        const rows = [], outside = [];
        for (const d of data.documents) {
            if (d.reason) {
                outside.push(d);
                continue;
            }
            const dependency = d.requires.find(key => !allowed.has(key) || omitted.has(key));
            const manual = omitted.has(d.key);
            if (closed ? !frozen.has(d.key) : dependency || manual) {
                if (automatic(d)) continue;
                outside.push({ ...d, manual, held: Boolean(dependency), review: true,
                    reason: !dependency ? 'Изключен от служителя' : documents.has(dependency)
                        ? 'Първо включете ' + title(documents.get(dependency)) : 'Липсва свързан документ' });
            } else rows.push(d);
        }
        rows.sort(dayOrder);
        outside.sort(dayOrder);
        const lines = rows.flatMap(d => d.lines);
        return {
            rows, outside, ...totals(rows), review: outside.filter(d => d.review), products: products(rows),
            qty: sum(lines.filter(l => !l.service), 'qty'), selected: rows.filter(d => !automatic(d)).length,
            manual: outside.filter(d => d.manual).length
        };
    }

    function groupBy(rows, key) {
        const groups = new Map();
        for (const row of rows) {
            const id = key(row);
            if (!groups.has(id)) groups.set(id, []);
            groups.get(id).push(row);
        }
        return groups;
    }

    function products(rows) {
        const parts = rows.flatMap(doc => doc.lines.map(line => ({ doc, line })));
        const groups = groupBy(parts, ({ line }) => JSON.stringify([line.productN, line.variantN, line.variant, line.service]));
        return Array.from(groups.values(), parts => {
            const lines = parts.map(p => p.line);
            const { name, variant, sku, service, unit } = lines[0];
            const prices = new Set(lines.filter(l => l.qty > 0).map(l => Math.round(l.gross / l.qty)));
            return { name, variant, sku, service, unit, parts, ...totals(lines),
                sold: sum(lines.filter(l => l.qty > 0), 'qty'), returned: -sum(lines.filter(l => l.qty < 0), 'qty'),
                qty: sum(lines, 'qty'), adjustment: sum(lines.filter(l => !l.qty), 'gross'),
                price: prices.size > 1 ? 'Различни' : prices.size ? money([...prices][0]) : '—' };
        }).sort((a, b) => Number(a.service) - Number(b.service) || b.gross - a.gross || a.name.localeCompare(b.name, 'bg'));
    }

    const euro = new Intl.NumberFormat('bg-BG', { useGrouping: 'always', minimumFractionDigits: 2, maximumFractionDigits: 2 });
    const money = value => euro.format(value / 100) + ' €';
    const date = value => value.split('-').reverse().join('.');
    const title = d => (d.type === 'refund' && d.gross > 0 ? 'Отмяна на връщане' : typeLabel[d.type]) + ' №' + d.no;
    const refundLabel = net => net > 0 ? 'Отменени връщания' : 'Върнати капара';
    const productName = line => [line.name, line.variant].filter(Boolean).join(' · ');
    const quantity = line => line.service ? 'Услуга' : line.qty ? line.qty + ' ' + (line.unit || 'бр.') : 'Само цена';
    const escape = value => String(value ?? '').replace(/[&<>"']/g, c =>
        ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' })[c]);
    const icon = name => name ? `<i class="bi bi-${name}" aria-hidden="true"></i>` : '';
    const button = (go, label, cls = 'link', glyph = '', attrs = '') =>
        `<button type="button" class="${cls}" data-go="${escape(go)}" ${attrs}>${icon(glyph)}${escape(label)}</button>`;
    const source = d => button('doc:' + d.key, title(d));
    const badge = (text, cls = 'muted') => `<span class="aw-tag ${cls}">${escape(text)}</span>`;
    const amount = (cents, bold = false) => {
        const tag = bold ? 'strong' : 'span';
        return `<${tag} class="${cents < 0 ? 'neg' : ''}">${money(cents)}</${tag}>`;
    };

    // Cells accept markup (buttons, money, badges). Escape all source text at its point of insertion.
    function table(headers, rows, numeric, footer) {
        const classes = headers.map((header, i) => numeric.includes(i) ? 'num' : header === 'Сравнение' ? 'bar-cell' : '');
        const heading = headers.map((h, i) => `<th class="${classes[i]}" scope="col">${escape(h)}</th>`).join('');
        const tr = cells => '<tr>' + cells.map((cell, i) =>
            `<td class="${classes[i]}" data-label="${escape(headers[i])}">${cell}</td>`).join('') + '</tr>';
        return `<table><thead><tr>${heading}</tr></thead><tbody>${rows.map(tr).join('')}</tbody>
            ${footer ? '<tfoot>' + tr(footer) + '</tfoot>' : ''}</table>`;
    }

    function summary(values, counts = false) {
        const metric = (label, value, cls = '') => `<div class="${cls}"><dt>${label}</dt><dd>${amount(value, true)}</dd></div>`;
        const count = (label, value) => `<div class="between"><dt>${label}</dt><dd><b>${value}</b></dd></div>`;
        const byType = type => report.rows.filter(d => d.type === type).length;
        const cash = byType('deposit') + byType('deduct') + byType('refund') + byType('prior');
        return `<dl class="aw-panel summary">
            ${metric('Общо с ДДС', values.gross, 'total')}${metric('Данъчна основа', values.net)}${metric('ДДС', values.vat)}
            ${counts ? `<div>${count('Стокови разписки', byType('sale'))}${count('Кредитни разписки', report.rows.filter(correction).length)}
                ${cash ? count('Записи за капаро', cash) : ''}</div>` : ''}</dl>`;
    }

    function notice() {
        const { review, manual } = report;
        if (!review.length) return '';
        return `<div class="between note ${closed ? '' : 'caution'} mt-3">
            <div>${icon(closed ? 'check-circle' : 'exclamation-triangle')}
                <b>${closed ? 'Прегледани изключения' : 'За проверка'} · ${review.length}</b>
                ${manual ? ' · Изключени ръчно · ' + manual : ' · Извън сумата на отчета'}</div>
            ${button('review', 'Преглед на изключенията', 'link', 'chevron-right')}</div>`;
    }

    function tabs() {
        const entries = [['docs', 'Документи', report.rows.length], ['days', 'Дневна разбивка'], ['items', 'По артикули'],
            ['outside', 'Извън отчета', report.outside.length]];
        if (canPrint) entries.push(['print', 'Преглед и печат']);
        return `<nav class="tabs" aria-label="Разбивки">${entries.map(([key, text, count]) =>
            `<button type="button" data-go="tab:${key}" ${state.tab === key ? 'aria-current="page"' : ''}>
                ${key === 'print' ? icon('printer') : ''}${text}${count == null ? '' : badge(count)}</button>`).join('')}</nav>`;
    }

    const normalize = value => String(value ?? '').toLocaleLowerCase('bg').replace(/[№#]/g, '').trim();
    const matches = parts => normalize(parts.join(' ')).includes(normalize(state.search));
    function inSelection(d) {
        switch (state.selection) {
            case 'all': return true;
            case 'included': return !d.reason;
            case 'unchecked': return d.manual || d.held;
            case 'blocked': return d.reason && !allowed.has(d.key);
            default: return !d.reason || allowed.has(d.key);
        }
    }

    function inCategory(d) {
        switch (state.filter) {
            case '': return true;
            case 'review': return d.review;
            case 'invoice': return !!d.invoice;
            case 'single': return !!d.singleNumber;
            case 'manual': return d.manual;
            case 'credits': return correction(d);
            case 'advances': return d.type === 'deposit' || automatic(d);
            default: return d.type === state.filter;
        }
    }

    function filtered() {
        if (state.tab === 'items') return report.products.filter(p => matches([p.sku, p.name, p.variant]));
        const rows = state.tab === 'outside' ? report.outside
            : [...report.rows, ...report.outside].filter(inSelection).sort(dayOrder);
        return rows.filter(d => (!state.store || d.store === state.store) && inCategory(d)
            && (!state.dateFrom || d.day >= state.dateFrom) && (!state.dateTo || d.day <= state.dateTo)
            && matches([d.no, d.order, d.buyer, d.origin, d.invoice, d.singleNumber, d.note, d.reason, title(d), d.store, date(d.day)]));
    }

    function filters() {
        const input = state.tab === 'items' ? 'Код, артикул или вариант' : 'Номер, поръчка или клиент';
        const search = `<input type="search" id="search" autocomplete="off" placeholder="${input}" aria-label="${input}" value="${escape(state.search)}">`;
        const clear = button('clear', 'Изчисти филтрите');
        if (state.tab === 'items') return `<div class="filters">${search}${clear}</div>`;

        const select = (id, label, pairs) => `<select id="${id}" aria-label="${label}">${pairs.map(([value, name]) =>
            `<option value="${escape(value)}" ${value === state[id] ? 'selected' : ''}>${escape(name)}</option>`).join('')}</select>`;
        const boundary = (id, text) => `<label>${text}<input id="${id}" type="date" aria-label="${text} дата"
            min="${escape(data.month)}-01" max="${escape(data.through)}" value="${escape(state[id])}"></label>`;
        const outside = state.tab === 'outside';
        return `<div class="filters document-filters ${outside ? 'outside-filters' : ''}">
            ${search}
            ${outside ? '' : select('selection', 'Включване в отчета', [['', 'Допустими документи'], ['included', 'Включени в отчета'],
                ['unchecked', 'Неотметнати'], ['blocked', 'Без право на избор'], ['all', 'Всички документи']])}
            ${select('filter', outside ? 'Статус' : 'Вид документ', outside
                ? [['', 'Всички причини'], ['review', 'За проверка'], ['manual', 'Изключени ръчно'], ['invoice', 'Свързани с фактура'], ['single', 'Отчет продажба']]
                : [['', 'Всички видове'], ['sale', 'Стокови разписки'], ['credits', 'Кредитни разписки'], ['advances', 'Капаро и корекции']])}
            ${select('store', 'Склад', [['', 'Всички складове'], ...stores.map(s => [s, s])])}
            <div class="dates">${boundary('dateFrom', 'От')}${boundary('dateTo', 'До')}${clear}</div></div>`;
    }

    function dateError() {
        if (state.dateTo && state.dateFrom > state.dateTo)
            return 'Началната дата трябва да е преди или на крайната дата.';
        if ([state.dateFrom, state.dateTo].some(v => v && (v < data.month + '-01' || v > data.through)))
            return 'Изберете дати от ' + date(data.month + '-01') + ' до ' + date(data.through) + ' г.';
        return '';
    }

    function changeSelection(checked, key = '') {
        if (closed || !['docs', 'outside'].includes(state.tab) || dateError()) return;
        // Apply to all matching pages, never just the rendered page.
        const matching = filtered().filter(d => !key || d.key === key);
        const changed = matching.filter(editable);
        if (!changed.length) return;
        selectionReset = false;
        for (const d of changed) {
            if (checked) omitted.delete(d.key);
            else omitted.add(d.key);
        }
        // A bulk restore may include the source and its previously disabled credit in the same list.
        if (!key && checked) {
            for (const d of matching) {
                if (d.held && d.requires.every(k => allowed.has(k) && !omitted.has(k))) omitted.delete(d.key);
            }
        }
        saveOmissions();
        render();
        if (key) byId('choose-' + key)?.focus({ preventScroll: true });
    }

    function selectionTools(list) {
        const available = list.filter(editable);
        const chosen = available.filter(d => !d.reason).length;
        const autoCount = report.rows.length - report.selected;
        const count = allowed.size ? (closed ? 'Запазени' : 'Избрани') + ' за месеца · ' + report.selected + ' от ' + allowed.size : '';
        const selection = [count, autoCount ? 'Автоматични записи · ' + autoCount : ''].filter(Boolean).join(' · ');
        const bulk = (go, label, enabled) => button(go, label, '', '', enabled ? '' : 'disabled');
        return `<div class="between selection">
            <div><b>${selection || 'Няма включени документи'}</b> · ${amount(report.gross, true)}
                <small>${closed ? 'Приключен отчет · Изборът е заключен.' :
                    !available.length ? 'Няма документи за избор по филтъра.' :
                    'По филтъра · ' + chosen + ' от ' + available.length + ' избрани' + (list.length > pageSize ? ' на всички страници' : '')}</small></div>
            ${closed || !allowed.size ? '' : `<div class="buttons">${bulk('select-filtered', 'Отметни по филтъра', chosen < available.length)}
                ${bulk('unselect-filtered', 'Премахни отметките по филтъра', chosen > 0)}</div>`}</div>`;
    }

    function selectionBox(d) {
        if (automatic(d)) return `<span class="choose" title="Автоматичен запис">${icon('lock')}</span>`;
        return `<label class="choose"><input type="checkbox" id="choose-${escape(d.key)}"
            aria-label="Включи в отчета · ${escape(title(d))}" ${d.reason ? '' : 'checked'} ${editable(d) ? '' : 'disabled'}></label>`;
    }

    function singleReportLink(d) {
        if (!d.singleNumber || !d.singleDocumentN) return '';
        const url = root.dataset.document.replace(/\/0$/, '/' + d.singleDocumentN) + '?paper=report';
        return `<a class="aw-link" href="${escape(url)}" target="_blank" rel="noopener">Отчет продажба №${escape(d.singleNumber)} ${icon('box-arrow-up-right')}</a>`;
    }

    function documentTable(rows, outside = false, choices = false) {
        function documentCell(d) {
            const check = choices && (!outside || allowed.has(d.key)) ? selectionBox(d) : '';
            const hint = d.type === 'deduct' ? 'Автоматично при включена разписка' : d.type === 'refund' ? 'Автоматично по капарото' :
                d.type === 'prior' ? 'Уредена отделно · ' + money(d.paid) : '';
            const status = !outside && (d.reason || hint);
            return `<div class="doc-cell">${check}<div>${source(d)}
                <small>${date(d.day)} г.${d.origin ? ' · по стокова №' + escape(d.origin) : ''}</small>
                ${status ? `<small class="${d.reason ? 'explanation' : ''}">${escape(status)}</small>` : ''}</div></div>`;
        }
        const headers = ['Документ', 'Получател', 'Склад', ...(outside ? ['Причина'] : ['Основа', 'ДДС']), 'С ДДС'];
        return table(headers, rows.map(d => [
            documentCell(d),
            `<div>${escape(d.buyer)}<small>Поръчка №${d.order}${d.kind === 'contact' ? ' · На дребно' : ''}</small></div>`,
            escape(d.store || '—'),
            ...(outside ? [`<span>${d.review ? badge(closed ? 'Прегледано' : 'За проверка', '') : badge('Извън отчета')}
                <small>${singleReportLink(d) || escape(d.reason)}</small></span>`] : [amount(d.net), amount(d.vat)]),
            amount(d.gross, true)
        ]), outside ? [4] : [3, 4, 5]);
    }

    function dayTable(print = false) {
        const groups = groupBy(report.rows, d => d.day);
        const days = Array.from(groups, ([day, docs]) => ({ day, docs, ...totals(docs) }));
        if (!days.length) return '<p class="empty">Няма включени документи за периода.</p>';
        const max = Math.max(1, ...days.map(d => Math.abs(d.gross)));
        const bar = d => `<div class="bar" aria-hidden="true"><i class="${d.gross < 0 ? 'negative' : ''}"
            style="width:${Math.max(1, Math.abs(d.gross) / max * 100)}%"></i></div>`;
        const headers = ['Дата', 'Записи', ...(print ? [] : ['Сравнение']), 'Основа', 'ДДС', 'Общо с ДДС'];
        return table(headers, days.map(d => [
            print ? date(d.day) : button('day:' + d.day, date(d.day), 'link', 'chevron-right'), d.docs.length,
            ...(print ? [] : [bar(d)]), amount(d.net), amount(d.vat), amount(d.gross, true)
        ]), print ? [1, 2, 3, 4] : [1, 3, 4, 5],
        ['Общо за месеца', report.rows.length, ...(print ? [] : ['']), money(report.net), money(report.vat), money(report.gross)]);
    }

    function itemTable(rows, print = false) {
        return table(['Артикул или услуга', 'Ед. цена с ДДС', 'Продадени', 'Върнати', 'Нетно', 'С ДДС'], rows.map(p => [
            (print ? escape(productName(p)) : button('item:' + report.products.indexOf(p), productName(p))) +
                `<small>${p.sku ? 'Код ' + escape(p.sku) : ''}${p.adjustment ? ' · Корекция ' + money(p.adjustment) : ''}</small>`,
            p.price, p.service ? '—' : p.sold, p.service ? '—' : p.returned,
            p.service ? 'услуга' : p.qty + ' ' + escape(p.unit || 'бр.'), amount(p.gross, true)
        ]), [1, 2, 3, 4, 5], print ? ['Общо', '', '', '', report.qty + ' бр.', money(sum(rows, 'gross'))] : null);
    }

    function reconciliation() {
        const deposits = amountFor('deposit'), deductions = amountFor('deduct'), refunds = amountFor('refund');
        const parts = ['Стоки и услуги ' + money(sum(report.products, 'gross'))];
        if (deposits) parts.push('получени капара ' + money(deposits));
        if (refunds) parts.push(refundLabel(refunds).toLowerCase() + ' ' + money(refunds));
        if (deductions) parts.push('приспаднати капара ' + money(deductions));
        const count = report.products.length === 1 ? '1 позиция' : report.products.length + ' позиции';
        return `<div class="note"><b>${count} · ${report.qty} бр. стоки</b> · ${parts.join(' · ')}
            ${parts.length > 1 ? ` · <b>Общо ${money(report.gross)}</b>
                <small>Капарата участват в сумата на отчета без допълнителен артикул или количество.</small>` : ''}</div>`;
    }

    function results() {
        if (state.tab === 'days') return dayTable();
        if (dateError()) return `<p class="alert alert-warning m-3" role="alert">${escape(dateError())}</p>`;
        const list = filtered();
        const pages = Math.max(1, Math.ceil(list.length / pageSize));
        state.page = Math.max(1, Math.min(pages, state.page));
        const start = (state.page - 1) * pageSize;
        const rows = list.slice(start, start + pageSize);
        const product = state.tab === 'items';
        const contents = !rows.length ? '<p class="empty">Няма съвпадения.</p>'
            : product ? itemTable(rows) : documentTable(rows, state.tab === 'outside', true);
        const page = (step, glyph, label) => button('page:' + (state.page + step), '', '', glyph,
            `aria-label="${label}" ${state.page + step > pages || state.page + step < 1 ? 'disabled' : ''}`);
        return `${state.tab === 'docs' ? selectionTools(list) : ''}${contents}
            <div class="between pages">
                <span>${list.length ? 'Записи ' + (start + 1) + '–' + (start + rows.length) + ' от ' + list.length : '0 записа'}
                    · Общо по филтъра <b>${money(sum(list, 'gross'))}</b></span>
                ${pages > 1 ? `<div class="buttons">${page(-1, 'chevron-left', 'Предишна страница')} ${state.page} от ${pages}
                    ${page(1, 'chevron-right', 'Следваща страница')}</div>` : ''}</div>
            ${product ? '<div class="p-3">' + reconciliation() + '</div>' : ''}`;
    }

    function taxTable() {
        const entries = report.rows.flatMap(d => d.lines.length ? d.lines : [d]);
        const groups = groupBy(entries, entry => entry.rate);
        const amounts = row => [money(row.net), money(row.vat), amount(row.gross, true)];
        const rates = Array.from(groups, ([rate, rows]) => [rate + '%', ...amounts(totals(rows))]);
        return table(['Ставка', 'Данъчна основа', 'ДДС', 'Общо с ДДС'], rates, [1, 2, 3],
            rates.length === 1 ? null : ['Общо', ...amounts(report)]);
    }

    function papers() {
        const mast = heading => `<div class="mast">
            <img src="${escape(root.dataset.logo)}" width="124" alt="Алгара">
            <div><h2>${heading}</h2><strong>${closed ? 'Отчет №' + escape(data.number) : 'Проект без номер'}</strong></div>
            <div>${closed ? 'Съставен на' : 'Към дата'}<br><b>${date(data.created || data.through)} г.</b></div></div>
            <div class="between"><b>${escape(data.company)} · ЕИК ${escape(data.registration)}</b>
                <span>${date(data.month + '-01')} – ${date(data.through)} г.</span></div>
            <p>${escape([data.vatNumber, data.address].filter(Boolean).join(' · '))}</p>
            <p>Търговски обект · Магазин (включително предаванията от цеха)</p>`;
        const main = state.paper === 'main';
        const refunds = amountFor('refund');
        return `<article class="aw-panel paper" ${main ? '' : 'hidden'}>
            ${mast('Отчет за извършените продажби')}
            <h3>Продажби без фактура</h3>${taxTable()}
            <h3>Дневна разбивка</h3>${dayTable(true)}
            <p>Стокови разписки · ${report.rows.filter(d => d.type === 'sale').length} &nbsp;
                Кредитни разписки · ${report.rows.filter(correction).length}</p>
            ${report.rows.some(d => automatic(d) || d.type === 'deposit') ?
                `<p>Получени капара · ${money(amountFor('deposit'))} &nbsp; ${refundLabel(refunds)} · ${money(refunds)}
                    &nbsp; Приспадания · ${money(amountFor('deduct'))}</p>` : ''}
            <div class="between sign"><div>Съставил &nbsp; ${escape(data.author || '___________________')}</div>
                <div>Подпис &nbsp; __________________</div></div>
            </article>
            <article class="aw-panel paper ${state.appendix ? '' : 'print-skip'}" ${main ? 'hidden' : ''}>
                ${mast('Приложение по артикули')}
                <h3>Стоки и услуги · Единични цени след отстъпка</h3>
                ${itemTable(report.products, true)}<div class="mt-3">${reconciliation()}</div>
            </article>`;
    }

    function printControls() {
        const choice = (id, name) => button('paper:' + id, name, '', '', `aria-pressed="${state.paper === id}"`);
        return `<div class="print-controls">
            <div class="between"><div class="buttons">${choice('main', 'Отчет')}${choice('items', 'Приложение')}</div>
                ${button('print', state.appendix ? 'Печат с приложение' : 'Печат само на отчета', 'primary', 'printer',
                    report.rows.length ? '' : 'disabled')}</div>
            <div class="between mt-2"><label class="check">
                <input type="checkbox" id="appendix" ${state.appendix ? 'checked' : ''}>Включи приложение с разбивка по артикули
                </label><small>Печатът включва целия избор за месеца независимо от филтрите.</small></div></div>`;
    }

    function itemDetails(product) {
        const name = productName(product);
        const quantities = product.service ? 'Услуга' : `Продадени ${product.sold} · Върнати ${product.returned}
            · Общо ${product.qty} ${escape(product.unit || 'бр.')}`;
        const rows = product.parts.map(({ doc, line }) => [
            source(doc) + `<small>${date(doc.day)} г. · ${escape(doc.store)}</small>`,
            escape(quantity(line)), line.qty ? money(Math.round(line.gross / line.qty)) : '—', amount(line.gross, true)
        ]);
        return [name, `<div class="mb-3">${badge('Код ' + (product.sku || '—'))} &nbsp; ${quantities}</div>
            ${summary(product)}<h3>Разписки по дати</h3>
            ${table(['Документ', 'Количество', 'Ед. цена', 'Стойност с ДДС'], rows, [1, 2, 3])}
            ${product.adjustment ? '<p class="note mt-3">Намалението на цената не променя броя на стоките.</p>' : ''}`];
    }

    function periodLink(day) {
        const month = day?.slice(0, 7);
        if (!month || month === data.month) return '';
        const url = root.dataset.period + '?month=' + encodeURIComponent(month);
        return `<a class="aw-link" href="${escape(url)}">Към отчета за ${escape(month.split('-').reverse().join('.'))} г.</a>`;
    }

    function related(d) {
        const all = [...report.rows, ...report.outside];
        const sections = [];
        if (d.origin) {
            const parent = d.originN && all.find(x => x.type === 'sale' && x.documentN === d.originN);
            sections.push('По ' + (parent ? source(parent) : 'стокова разписка №' + escape(d.origin)));
        }
        if (d.type === 'sale') {
            for (const other of all.filter(x => x.originN && x.originN === d.documentN)) {
                sections.push(`${source(other)} · ${amount(other.gross)}${other.reason ? ' · Извън отчета' : ''}`);
            }
            const offsets = report.rows.filter(x => x.type === 'deduct' && x.originN === d.documentN);
            if (offsets.length) sections.push('При предаване · ' + amount(d.gross + sum(offsets, 'gross'), true));
        }
        if (d.type === 'deposit' || automatic(d)) {
            if (d.type === 'prior') sections.push('Разлика за минал период · ' + amount(d.paid) + ' · без промяна на текущата сума');
            const payment = d.originalPaymentN || d.paymentN;
            const connected = all.filter(x => x.key !== d.key && payment && (x.originalPaymentN || x.paymentN) === payment);
            for (const other of connected) sections.push(`${source(other)} · ${date(other.day)} г. · ${amount(other.gross)}`);
            if (d.fromNumber) sections.push('Отчет №' + escape(d.fromNumber));
            if (d.originalPaymentN) sections.push('По плащане №' + escape(d.originalPaymentN));
        }
        if (d.originalDay) sections.push(date(d.originalDay) + ' г. ' + periodLink(d.originalDay));
        if (d.invoice) {
            const siblings = all.filter(x => x.invoice === d.invoice && x.type === 'sale');
            sections.push(escape(d.category || 'Фактура') + ' №' + escape(d.invoice)
                + (d.invoiceDay ? ' от ' + date(d.invoiceDay) + ' г.' : ''));
            if (siblings.length > 1) sections.push(siblings.map(source).join(' · '));
        }
        if (d.singleNumber) sections.push(singleReportLink(d));
        if (d.note) sections.push('Кредитно известие №' + escape(d.note));
        if (closed && !d.reason && d.type === 'sale')
            sections.push(icon('lock') + ' Разписката е в приключен отчет и е защитена от последващо фактуриране.');
        return sections.length ? '<div class="note mt-3">' + sections.join('<br>') + '</div>' : '';
    }

    function documentDetails(d) {
        const field = (label, text) => `<div><dt>${label}</dt><dd>${escape(text)}</dd></div>`;
        const lines = d.lines.map(line => [
            escape(productName(line)) + `<small>${escape(line.sku)} · ДДС ${line.rate}%</small>`,
            escape(quantity(line)), amount(line.net), amount(line.vat), amount(line.gross, true)
        ]);
        const url = d.documentN && !automatic(d) ? root.dataset.document.replace(/\/0$/, '/' + d.documentN) : '';
        return [title(d), `<dl class="info">
            ${field('Дата и склад', date(d.day) + ' г. · ' + (d.store || '—'))}${field('Поръчка', '№' + d.order)}
            ${field('Получател', d.buyer)}${field('Вид получател', kindLabel[d.kind] || kindLabel.unknown)}</dl>
            <div class="mb-3">${d.reason ? badge('Извън отчета', '') + ' ' + escape(d.reason) : badge('Включено', 'good')}</div>
            ${summary(d)}
            ${lines.length ? '<h3>Стоки и услуги</h3>' + table(['Артикул', 'Количество', 'Основа', 'ДДС', 'С ДДС'], lines, [1, 2, 3, 4]) : ''}
            ${d.type === 'sale' ? `<p class="mt-3">Платено при издаване · ${money(d.paid)}</p>` : ''}
            ${d.type === 'credit' ? '<p class="mt-3">Променена е само цената. Броят на стоките е запазен.</p>' : ''}
            ${related(d)}
            ${url ? `<a class="aw-link mt-3" href="${escape(url)}" target="_blank" rel="noopener">Отвори разписката ${icon('box-arrow-up-right')}</a>` : ''}`];
    }

    function showDetail(action, key) {
        let heading, body;
        if (action === 'day') {
            const rows = report.rows.filter(d => d.day === key);
            heading = 'Продажби за ' + date(key) + ' г.';
            body = summary(totals(rows)) + '<h3>Включени документи</h3>' + documentTable(rows);
        } else if (action === 'item') {
            [heading, body] = itemDetails(report.products[Number(key)]);
        } else {
            const row = [...report.rows, ...report.outside].find(d => d.key === key);
            [heading, body] = documentDetails(row);
        }
        if (!detail.open) trail.length = 0;
        trail.push([action, key]);
        detail.innerHTML = `<div class="dialog-head between">
            ${trail.length > 1 ? button('back', 'Назад', 'link', 'arrow-left') : ''}
            <h2 id="detail-heading">${escape(heading)}</h2>
            ${button('dismiss', '', '', 'x-lg', 'aria-label="Затвори" autofocus')}</div>
            <div class="dialog-body">${body}</div>`;
        if (!detail.open) detail.showModal();
        detail.scrollTop = 0;
    }

    function selectionWarning() {
        return selectionReset ? '<p class="note caution mb-3" role="alert">Документите са променени. Предишните изключвания не са приложени. Прегледайте отметките отново.</p>' : '';
    }

    function closeReview() {
        if (!form || closed || !report.rows.length) return;
        const checks = report.review.map(d => [
            escape(title(d)) + `<small>Поръчка №${d.order} · ${escape(d.buyer)}</small>`, escape(d.reason), amount(d.gross)
        ]);
        byId('review').innerHTML = `${selectionWarning()}${summary(report)}
            <p class="mt-3">Избрани документи · ${report.selected} · Автоматични записи · ${report.rows.length - report.selected}</p>
            ${report.manual ? `<p class="note caution mt-3">Ръчно изключени документи · ${report.manual}. Те остават извън сумата.</p>` : ''}
            <h3>Извън отчета · ${report.outside.length} &nbsp; ${badge('За проверка · ' + checks.length, '')}</h3>
            ${checks.length ? table(['Документ', 'Причина', 'С ДДС'], checks, [2]) : '<p>Няма неизяснени документи.</p>'}
            ${report.outside.length ? button('tab:outside', 'Преглед на всички извън отчета', 'link', 'chevron-right') : ''}`;
        form.elements.Confirmed.checked = false;
        submit.disabled = true;
        confirmation.showModal();
        confirmation.scrollTop = 0;
    }

    function render() {
        report = project();
        const print = state.tab === 'print';
        byId('report-content').innerHTML = `<div class="no-print">
            ${selectionWarning()}${summary(report, true)}${notice()}
            <section id="breakdown" class="aw-panel breakdown mt-3">${tabs()}
                ${print ? printControls() : `${state.tab === 'days' ? '' : filters()}
                    <div id="results" aria-live="polite">${results()}</div>`}</section>
            </div>${print ? papers() : ''}`;
        if (form) {
            form.elements.Omitted.value = JSON.stringify([...omitted]);
            form.elements.Included.value = JSON.stringify(report.rows.map(d => d.key));
            form.elements.Confirmed.checked = false;
            submit.disabled = true;
            byId('close-month').disabled = !report.rows.length;
            byId('empty-choice').hidden = !!report.rows.length;
        }
    }

    function clearFilters() {
        Object.assign(state, { page: 1, selection: '', store: '', filter: '', search: '', dateFrom: '', dateTo: '' });
    }

    function tab(name, filter = '') {
        if (name === 'print' && !canPrint) return;
        if (confirmation?.open) confirmation.close();
        clearFilters();
        Object.assign(state, { tab: name, filter, paper: 'main' });
        render();
        const panel = byId('breakdown');
        const top = panel.getBoundingClientRect().top;
        if (top < 0 || top > window.innerHeight * .65) panel.scrollIntoView();
    }

    root.addEventListener('click', event => {
        const control = event.target.closest('button[data-go]');
        if (!control || control.disabled) return;
        const [action, ...rest] = control.dataset.go.split(':');
        const key = rest.join(':');
        switch (action) {
            case 'tab': tab(key); break;
            case 'review': tab('outside', 'review'); break;
            case 'clear': clearFilters(); render(); break;
            case 'page':
                state.page = Number(key);
                byId('results').innerHTML = results();
                byId('breakdown').scrollIntoView();
                break;
            case 'select-filtered': case 'unselect-filtered': changeSelection(action === 'select-filtered'); break;
            case 'day': case 'doc': case 'item': showDetail(action, key); break;
            case 'back': trail.pop(); showDetail(...trail.pop()); break;
            case 'dismiss': control.closest('dialog').close(); break;
            case 'paper': state.paper = key; render(); break;
            case 'print': if (canPrint) window.print(); break;
            case 'close': closeReview(); break;
        }
    });

    function search(input) {
        state[input.id] = input.value;
        state.page = 1;
        byId('results').innerHTML = results();
    }
    root.addEventListener('input', event => {
        if (event.target.id === 'search') search(event.target);
    });
    root.addEventListener('change', event => {
        const { id, checked } = event.target;
        if (id.startsWith('choose-')) changeSelection(checked, id.slice(7));
        else if (['store', 'filter', 'selection', 'dateFrom', 'dateTo'].includes(id)) search(event.target);
        else if (id === 'appendix') {
            state.appendix = checked;
            render();
            byId('appendix').focus({ preventScroll: true });
        } else if (event.target === form?.elements.Confirmed) submit.disabled = !checked;
    });

    form?.addEventListener('submit', event => {
        if (!confirmation.open || submit.disabled || !form.elements.Confirmed.checked || !report.rows.length) event.preventDefault();
        else submit.disabled = true;
    });

    let report;
    clearFilters();
    if (root.dataset.error === '1' && !closed) saveOmissions();
    render();
})();
