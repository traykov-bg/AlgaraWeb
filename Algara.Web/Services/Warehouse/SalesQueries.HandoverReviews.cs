using System.Security.Cryptography;
using System.Text.Json;
using Algara.Data.Models;
using Algara.Web.Services.Checkout;
using Algara.Web.ViewModels.Admin;
using Microsoft.EntityFrameworkCore;

namespace Algara.Web.Services.Warehouse;

public sealed partial class SalesQueries
{
    internal async Task<int?> ExistingHandoverAsync(int orderN, CancellationToken ct)
    {
        if (await CompanyAsync(ct) is not { } company) return null;
        return await Documents(company.N).Where(d => d.OrderN == orderN && d.DocumentTypeN == DocumentType.Receipt)
            .Select(d => (int?)d.N).SingleOrDefaultAsync(ct);
    }

    internal sealed record HandoverEvidence(Order Order, HandoverReviewQueue.Entry Entry,
        LateReceiptPlan? Plan, string? Problem, HandoverReviewPayment[] Payments,
        HandoverReviewStock Stock, string Version, HandoverDateReview? DeliveryDate,
        HandoverDateRules.StatusEvent[] Events, bool CatalogueSale);

    // Use the same evidence for the initial display and the locked recheck. The token never
    // contains names, payment details, notes or stock figures.
    internal async Task<HandoverEvidence?> ReviewEvidenceAsync(int companyN, int orderN, CancellationToken ct)
    {
        var entry = await HandoverReviewQueue.Entries(db, companyN).SingleOrDefaultAsync(e => e.OrderN == orderN, ct);
        if (entry == null) return null;
        var activation = await db.WarehouseActivations.AsNoTracking().Where(a => a.CompanyN == companyN)
            .Select(a => new { a.ActivatedAtUtc, a.StockDocumentsEnabled, a.AccountingDocumentsEnabled })
            .SingleOrDefaultAsync(ct);
        if (activation == null) return null;
        var order = await db.Orders.AsNoTracking().Include(o => o.OrderItems).SingleAsync(o => o.N == orderN, ct);
        LateReceiptPlan? plan = null;
        string? problem = null;
        if (!entry.Done)
        {
            (plan, problem) = await LateReceiptPlan.ReadAsync(db, order, companyN, ReportToday, ct);
            if (OrderLifecycleService.WaitingForManufacture(order))
            {
                problem = "Първо отбележете готовността на индивидуалните изделия.";
                plan = null;
            }
        }

        var payments = await EffectiveOrderPayments().Where(p => p.OrderN == orderN)
            .OrderBy(p => p.PaidOn).ThenBy(p => p.N)
            .Select(p => new HandoverReviewPayment(p.N, p.PaidOn, p.Amount, p.MethodName, p.Kind)).ToArrayAsync(ct);
        var holds = await db.StoreReservations.AsNoTracking().Where(r => r.OrderItem.OrderN == orderN &&
                r.StoreStock.Store.Partner.CompanyPartnerN == companyN)
            .OrderBy(r => r.N).Select(r => new
            {
                r.N, r.Quantity, r.StoreStockN, r.RowVersion, r.StoreStock.StoreN,
                Store = r.StoreStock.Store.Partner.SiteName, OnHand = r.StoreStock.Quantity,
                Free = r.StoreStock.Quantity - r.StoreStock.ReservedQuantity
            }).ToArrayAsync(ct);
        var movement = await db.ActiveDocuments.Where(d => d.OrderN == orderN &&
                d.DocumentTypeN == DocumentType.OrderIssue && d.Store.Partner.CompanyPartnerN == companyN)
            .Select(d => new { d.N, d.RowVersion, Store = d.Store.Partner.SiteName,
                Quantity = d.Items.Where(i => !i.IsService && i.StockValue != null).Sum(i => -i.Quantity) })
            .SingleOrDefaultAsync(ct);
        var goods = order.OrderItems.Where(i => !i.IsService).OrderBy(i => i.N).ToArray();
        // Physical/free counts refer to a single position only. Never add unrelated variants.
        var position = holds.Length > 0 && holds.All(h => h.StoreStockN == holds[0].StoreStockN)
            ? holds[0] : null;
        var deducted = entry.ReceiptN.HasValue ? goods.Sum(i => i.Quantity) :
            movement?.Quantity ?? goods.Sum(i => i.DeductedQuantity);
        var stock = new HandoverReviewStock(deducted, holds.Sum(h => h.Quantity), position?.OnHand, position?.Free,
            OrderTime.Day(activation.ActivatedAtUtc), movement?.Store ?? position?.Store, plan?.Description);
        var events = await db.Set<OrderEvent>().Where(e => e.OrderN == orderN &&
                (e.Action == "StatusChanged" || e.Action == "Submitted" || e.Action == "StaffCreated" ||
                 e.Action == "HandoverCancelled"))
            .OrderBy(e => e.N).Select(e => new HandoverDateRules.StatusEvent(e.N, e.Action, e.Status, e.OccurredAtUtc))
            .ToArrayAsync(ct);
        var deliveryDate = HandoverDateRules.Review(order, entry, payments.Sum(p => p.Amount), events, ReportToday);
        var catalogueSale = entry.ReceiptN is int receiptN
            ? await db.DocumentItems.AnyAsync(i => i.DocumentN == receiptN && i.IsCatalogueIssue, ct)
            : plan?.Kind == LateIssue.Catalogue || deliveryDate != null && entry.Row().Day is DateOnly day &&
                day < stock.Activated && !entry.HasIssue && holds.Length == 0 &&
                goods.Length > 0 && goods.All(i => i.DeductedQuantity == i.Quantity);
        var version = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            companyN, activation, entry, order.RowVersion, plan, problem, payments, holds, movement, events, deliveryDate,
            Items = goods.Select(i => new { i.N, i.ProductN, i.VariantN, i.Quantity, i.ReservedQuantity, i.DeductedQuantity })
        })));
        return new(order, entry, plan, problem, payments, stock, version, deliveryDate, events, catalogueSale);
    }

    private async Task<HandoverReviewPeriod[]> ReviewPeriodsAsync(HandoverEvidence data, CancellationToken ct)
    {
        var row = data.Entry.Row();
        var dates = data.Payments.Select(p => (DateOnly?)p.Day).Append(row.Day);
        var periods = new List<HandoverReviewPeriod>();
        foreach (var date in dates.OfType<DateOnly>().Select(d => new DateOnly(d.Year, d.Month, 1)).Distinct().Order())
        {
            var report = await SalesReportAsync(date, ct);
            if (report == null) continue;
            var included = report.Number == null ? report.Documents.Where(d => d.Reason == null)
                : report.Documents.Where(d => report.Included.Contains(d.Key));
            var selected = included.ToArray();
            periods.Add(new(date, report.Number, selected.Sum(d => d.Gross) / 100m,
                selected.Any(d => d.Order == row.OrderN && d.Type == "sale")));
        }
        return periods.ToArray();
    }

    // Only the visible page needs the short stock hints. Eligibility always comes from
    // LateReceiptPlan, never from a summary in the list.
    private async Task<HandoverReviewRow[]> StockHintsAsync(HandoverReviewQueue.Entry[] entries,
        DateOnly activated, CancellationToken ct)
    {
        var ids = entries.Where(e => e.Row().State == "Open").Select(e => e.OrderN).ToArray();
        if (ids.Length == 0) return entries.Select(e => e.Row()).ToArray();
        var goods = (await db.OrderItems.Where(i => ids.Contains(i.OrderN) && !i.IsService)
            .Select(i => new { i.OrderN, i.Quantity, Reserved = db.StoreReservations
                .Where(r => r.OrderItemN == i.N).Sum(r => r.Quantity) }).ToListAsync(ct)).ToLookup(i => i.OrderN);
        return entries.Select(e =>
        {
            var row = e.Row();
            if (row.State != "Open") return row;
            var items = goods[row.OrderN];
            var hint = row.Day == null ? "Проверете датата" :
                e.HasIssue ? "Изписано по поръчката" :
                !items.Any() ? "Само услуги" :
                row.Day < activated ? "Преди активирането на склада" :
                items.All(i => i.Quantity == i.Reserved) ? "Пълен резерв" : "Проверете резерва";
            return row with { Hint = hint };
        }).ToArray();
    }

    private async Task<HandoverReviewEvent[]> ReviewHistoryAsync(int companyN, HandoverEvidence data,
        bool showNotes, CancellationToken ct)
    {
        var entry = data.Entry;
        var history = await HandoverReviewQueue.Decisions(db, companyN, entry.OrderN)
            .Select(r => new HandoverReviewEvent(r.Action, showNotes ? r.Reason : "", r.Created, r.ActorName))
            .ToListAsync(ct);
        foreach (var e in data.Events)
        {
            var time = new DateTimeOffset(e.OccurredAtUtc, TimeSpan.Zero);
            if (data.DeliveryDate != null)
            {
                var action = e.Action switch
                {
                    "Submitted" or "StaffCreated" => "Submitted",
                    "StatusChanged" when e.Status is OrderStatus.Confirmed or OrderStatus.Shipped or OrderStatus.Delivered
                        => e.Status.ToString(),
                    _ => null
                };
                if (action != null) history.Add(new(action, "", time, ""));
            }
            else if (e.Action == "StatusChanged" && e.Status is OrderStatus.Shipped or OrderStatus.Delivered)
                history.Add(new("Handover", e.Status == OrderStatus.Shipped ? "Изпратена" : "Доставена", time, ""));
        }
        var confirmations = await db.Set<OrderEvent>().Where(e => e.OrderN == entry.OrderN && e.Action == HandoverDateRules.Action)
            .Select(e => new { e.OccurredAtUtc, e.Details }).ToArrayAsync(ct);
        foreach (var e in confirmations)
            if (HandoverDateRules.Confirmation.Read(e.Details) is { } saved && saved.CompanyN == companyN)
                history.Add(new("DateConfirmed", saved.Summary(showNotes),
                    new DateTimeOffset(e.OccurredAtUtc, TimeSpan.Zero), saved.ActorName));
        if (entry.ReceiptN is int n)
        {
            var receipt = await Documents(companyN).Where(d => d.N == n)
                .Select(d => new { d.Number, d.CreatedAtUtc, d.CreatedByName }).SingleOrDefaultAsync(ct);
            if (receipt != null)
                history.Add(new("Issued", $"Стокова разписка №{receipt.Number}",
                    new DateTimeOffset(receipt.CreatedAtUtc, TimeSpan.Zero), receipt.CreatedByName));
        }
        return history.OrderByDescending(e => e.Created).ToArray();
    }

    internal async Task<HandoverReviewPage?> HandoverReviewsAsync(bool done, int? orderN, int page,
        bool manage, bool showStock, bool showPayments, bool showReports, Func<int, int, string, string> protect,
        string? error, CancellationToken ct, Func<int, int, string, string>? protectDate = null)
    {
        var company = await CompanyAsync(ct);
        if (company == null || await WarehouseCutover.ActiveCompanyAsync(db, ct) != company.N) return null;
        var mode = await OrderDocumentModes.GetAsync(db, ct);
        var entries = HandoverReviewQueue.Entries(db, company.N);
        var pending = await HandoverReviewQueue.Group(entries, false).CountAsync(ct);
        var complete = await HandoverReviewQueue.Group(entries, true).CountAsync(ct);
        var selected = orderN.HasValue ? await ReviewEvidenceAsync(company.N, orderN.Value, ct) : null;
        if (orderN.HasValue && selected == null) return null;
        if (selected != null) done = selected.Entry.Done;
        var group = HandoverReviewQueue.Group(entries, done);
        const int size = HandoverReviewQueue.PageSize;
        var pages = Math.Max(1, ((done ? complete : pending) + size - 1) / size);
        if (orderN.HasValue)
            page = 1 + await group.CountAsync(e => e.OrderN > orderN.Value, ct) / size;
        page = Math.Clamp(page, 1, pages);
        var rows = await group.OrderByDescending(e => e.OrderN).Skip((page - 1) * size).Take(size).ToArrayAsync(ct);
        if (selected == null && rows.Length != 0)
            selected = await ReviewEvidenceAsync(company.N, rows[0].OrderN, ct);

        HandoverReviewDetail? detail = null;
        if (selected is { } data)
        {
            var o = data.Order;
            var history = await ReviewHistoryAsync(company.N, data, manage, ct);
            var ticket = manage && !data.Entry.ReceiptN.HasValue ? protect(company.N, o.N, data.Version) : null;
            var periods = showReports && showPayments && mode == OrderDocumentMode.Accounting
                ? await ReviewPeriodsAsync(data, ct) : [];
            var problem = mode == OrderDocumentMode.OrdersOnly ? OrderDocumentModes.StockDisabled :
                data.Problem == null || showStock ? data.Problem : "Преди издаване е нужна допълнителна проверка.";
            var freeDelivery = o.DeliveryAmount == 0 && o.OrderItems.Any(i => i.IsService && i.UnitPrice == 0 &&
                (OrderServiceLines.IsDelivery(i) || i.ProductName == "Доставка"));
            var date = data.DeliveryDate;
            if (date != null)
            {
                if (date.Problem == null && protectDate != null && manage)
                    date = date with { Ticket = protectDate(company.N, o.N, data.Version) };
                if (date.Problem == HandoverDateRules.FinancialReview && !showPayments)
                    date = date with { Problem = "Преди потвърждение е нужна допълнителна проверка." };
            }
            detail = new(data.Entry.Row(), o.OrderItems.Where(i => !i.IsService).Sum(i => i.Quantity),
                o.OrderItems.Count(i => i.IsService), o.DeliveryAmount, data.Entry.IssuedOn,
                showStock ? data.Stock : null, showPayments ? data.Payments : null,
                showPayments ? o.AmountDue - data.Payments.Sum(p => p.Amount) : null,
                periods, history, manage && data.Plan != null && problem == null,
                data.Entry.Done ? null : problem, manage && HandoverReviewQueue.MayLeave(data.Plan?.Kind), ticket, freeDelivery)
            {
                DeliveryDate = date,
                HistoricalInvoice = data.CatalogueSale && data.Entry.ReceiptN.HasValue,
                CheckInvoice = data.CatalogueSale && !string.IsNullOrWhiteSpace(o.InvoiceDetails) &&
                    (data.Entry.ReceiptN is not int n || await InvoiceLinkAsync(n, company.N, ct) == null)
            };
        }
        var list = showStock && selected != null && !done
            ? await StockHintsAsync(rows, selected.Stock.Activated, ct)
            : rows.Select(e => e.Row()).ToArray();
        return new(company.SiteName, mode, done, pending, complete, page, pages, list, detail, error);
    }
}
