using Algara.Data.Data;
using Algara.Data.Models;
using Algara.Web.Services.Payments;
using Algara.Web.ViewModels.Admin;
using Microsoft.EntityFrameworkCore;
using static Algara.Web.Services.Warehouse.SalesReportRules;

namespace Algara.Web.Services.Warehouse;

public sealed partial class SalesQueries
{
    internal DateOnly ReportToday => PaymentRules.Today(clock);

    public async Task<SalesReportRegister?> SalesReportsAsync(int page, int pageSize, CancellationToken ct)
    {
        if (await CompanyAsync(ct) is not { } company) return null;
        var query = db.SalesReports.AsNoTracking().Where(r => r.CompanyN == company.N);
        var count = await query.CountAsync(ct);
        pageSize = ReportPager.Normalize(pageSize);
        var pages = ReportPager.PageCount(count, pageSize);
        page = Math.Clamp(page, 1, pages);
        var reports = await query.OrderByDescending(r => r.InvoiceN).Skip((page - 1) * pageSize).Take(pageSize)
            .Select(r => new SalesReportRegistration(r.Period, r.Invoice.Number, r.Invoice.InvoiceDate,
                r.Invoice.ActorName, r.Invoice.NetAmount, r.Invoice.VatAmount, r.Invoice.TotalAmount,
                r.IsSingle ? r.Sources.Where(s => s.Kind == "Sale").Select(s => s.DocumentN).FirstOrDefault() : null))
            .ToArrayAsync(ct);
        return new(company.SiteName, reports, count, page, pages, pageSize);
    }

    public async Task<SalesReportData?> SalesReportAsync(DateOnly period, CancellationToken ct, int? reviewOrderN = null)
    {
        var today = ReportToday;
        if (period.Day != 1 || period > today || await CompanyAsync(ct) is not { } company) return null;
        var saved = await db.SalesReports.Where(r => !r.IsSingle && r.CompanyN == company.N && r.Period == period)
            .Select(r => r.Snapshot).SingleOrDefaultAsync(ct);
        if (saved != null) return Read(saved);
        if (await WarehouseCutover.ActiveCompanyAsync(db, ct) != company.N) return null;
        return await ReportDraftAsync(company, period, today, ct, reviewOrderN);
    }

    private IQueryable<ReportPayment> ReportPayments(int[] orders, DateOnly through) =>
        EffectiveOrderPayments().AsNoTracking().Where(p => orders.Contains(p.OrderN) &&
            p.CombinedInvoiceN == null && p.PaidOn <= through)
        .OrderBy(p => p.PaidOn).ThenBy(p => p.N).Select(p => new ReportPayment(p.N, p.OrderN, p.Kind,
            p.PaidOn, p.RecordedAtUtc, p.SubmissionId, p.Amount, p.ReversesN, p.Location));

    private IQueryable<ReportEntry> ReportHistory(int companyN, int[] orders) =>
        db.SalesReportSources.Where(s => orders.Contains(s.OrderN) && s.Report.CompanyN == companyN)
            .Select(s => new ReportEntry(s.OrderN, s.DocumentN, s.PaymentN, s.Kind, s.Report.Period, s.Report.Invoice.Number,
                s.NetAmount, s.TotalAmount, s.Report.IsSingle));

    // Fetch payments for the orders involved in this period, including the original receipts
    // of advances paid before this month. Never fetch invoice file contents or customer contacts.
    internal async Task<SalesReportData> ReportDraftAsync(Partner company, DateOnly month, DateOnly today, CancellationToken ct,
        int? reviewOrderN = null)
    {
        var through = Last(month) < today ? Last(month) : today;
        // A later standalone handover has already been billed in full, including any services.
        // A reissued receipt has a new document date but belongs to the original handover period.
        var documents = Documents(company.N).Where(d => d.StandaloneInvoiceN == null &&
            (d.HandoverOn ?? (d.OriginalCreatedAtUtc.HasValue ? d.PostedOn : d.DocumentDate)) >= month &&
            (d.HandoverOn ?? (d.OriginalCreatedAtUtc.HasValue ? d.PostedOn : d.DocumentDate)) <= through);
        var rows = await documents.Include(d => d.Items).Include(d => d.Partner)
            .OrderBy(d => d.N).ToListAsync(ct);

        // Orders without a handover belong to the one activated warehouse company.
        // Never import payments attached to another issuer's sale or advance.
        var reopened = ReopenedHandoverOrders(db.Documents, company.N);
        var payOrders = EffectiveOrderPayments().Where(p => p.CombinedInvoiceN == null &&
            p.PaidOn >= month && p.PaidOn <= through &&
            (p.Order.CreationChannel != "DirectSale" || reopened.Contains(p.OrderN)) &&
            !db.ActiveDocuments.Any(d => d.OrderN == p.OrderN && d.DocumentTypeN == DocumentType.Receipt &&
                d.Direction == DocumentDirection.Outgoing && d.Store.Partner.CompanyPartnerN != company.N) &&
            !db.InvoiceAdvances.Any(a => a.OrderN == p.OrderN && a.Invoice.CompanyN != company.N))
            .Select(p => p.OrderN);
        var ids = rows.Where(d => d.OrderN.HasValue).Select(d => d.OrderN!.Value)
            .Concat(await payOrders.Distinct().ToArrayAsync(ct)).Distinct().Order().ToArray();
        var report = new List<SalesReportDocument>();
        var reviews = new List<DepositReviewStatus>();
        DepositReviewContext? context = null;
        var retail = await RetailPartnerRegistry.Assigned(db).Select(p => (int?)p.N).SingleOrDefaultAsync(ct);
        var closed = (await db.SalesReports.Where(r => !r.IsSingle && r.CompanyN == company.N && r.Period != month)
            .Select(r => r.Period).ToArrayAsync(ct)).ToHashSet();
        var byOrder = rows.ToLookup(d => d.OrderN);
        foreach (var group in ids.Chunk(500))
        {
            var orders = await db.Orders.AsNoTracking().Where(o => group.Contains(o.N))
                .Select(o => new ReportOrder(o.N, o.PartnerN, o.ContactName, o.ContactPhone != null && o.ContactPhone.Trim() != "",
                    o.Status, o.CreationChannel == "DirectSale" && !reopened.Contains(o.N), o.TotalAmount,
                    o.InvoiceDetails != null && o.InvoiceDetails.Trim() != "",
                    o.Payments.Any(p => p.Kind == PaymentEntryKind.Allocation && p.CombinedInvoiceN == null))).ToListAsync(ct);
            var partners = await db.Partners.AsNoTracking().Where(p => db.Orders.Any(o =>
                    group.Contains(o.N) && o.PartnerN == p.N))
                .Select(p => new { p.N, p.CompanyPartnerN, p.SiteName }).ToDictionaryAsync(p => p.N, ct);
            var sales = (await Documents(company.N).Where(d => d.OrderN.HasValue && group.Contains(d.OrderN.Value) &&
                    d.DocumentTypeN == DocumentType.Receipt)
                .Select(d => new ReportHandover(d.N, d.OrderN!.Value, d.Number,
                    d.HandoverOn ?? (d.OriginalCreatedAtUtc.HasValue ? d.PostedOn : d.DocumentDate),
                    d.OriginalCreatedAtUtc ?? d.CreatedAtUtc, d.OriginalSubmissionId ?? d.SubmissionId, d.PartnerN)
                {
                    Catalogue = d.Items.Any(i => i.IsCatalogueIssue)
                })
                .ToListAsync(ct)).ToLookup(d => d.OrderN);
            var payments = (await ReportPayments(group, through).ToListAsync(ct)).ToLookup(p => p.OrderN);
            var bills = (await db.ActiveInvoiceReceipts.Where(r => group.Contains(r.OrderN) &&
                    r.Invoice.CompanyN == company.N && r.Invoice.Direction == DocumentDirection.Outgoing)
                .Select(r => new ReportBill(r.OrderN, r.DocumentN, r.Invoice.Number, r.Invoice.InvoiceDate,
                    r.ExternalFile != null ? "Външна фактура" : r.Invoice.Receipts.Count > 1 ? "Обща фактура" : "Фактура",
                    r.CreditNumbers))
                .ToListAsync(ct)).ToLookup(b => b.OrderN);
            var advanceBills = (await db.InvoiceAdvances.Where(a => group.Contains(a.OrderN!.Value) && a.Invoice.CompanyN == company.N)
                .Select(a => new ReportBill(a.OrderN!.Value, a.PaymentN!.Value, a.Invoice.Number, a.Invoice.InvoiceDate,
                    a.AdvanceFile != null ? "Външна авансова фактура" : "Авансова фактура", null)).ToListAsync(ct))
                .ToLookup(b => b.OrderN);
            var notes = (await db.InvoiceCreditNotes.Where(c => group.Contains(c.OrderN!.Value) &&
                    c.Invoice.CompanyN == company.N && c.Invoice.Direction == DocumentDirection.Outgoing)
                .Select(c => new ReportNote(c.OrderN!.Value, c.DocumentN, c.PaymentN, c.Invoice.Number)).ToListAsync(ct))
                .ToLookup(c => c.OrderN);
            var history = (await ReportHistory(company.N, group).ToListAsync(ct)).ToLookup(s => s.OrderN);
            var legacy = (await db.InvoiceItems.Where(i => i.Invoice.CompanyN == company.N &&
                    i.Invoice.InvoiceTypeN == InvoiceType.SalesReport &&
                    (i.Invoice.Status == "Issued" || i.Invoice.Status == "Closed"))
                .Join(db.DocumentItems.Where(l => l.Document.OrderN.HasValue && group.Contains(l.Document.OrderN.Value)),
                    i => i.DocumentItemN, l => l.N, (i, l) => l.DocumentN).Distinct().ToListAsync(ct)).ToHashSet();

            var latest = await db.DepositReviews.AsNoTracking().Where(r => r.CompanyN == company.N &&
                    r.Period == month && group.Contains(r.OrderN))
                .GroupBy(r => r.OrderN).Select(g => g.OrderByDescending(r => r.N).First())
                .ToDictionaryAsync(r => r.OrderN, ct);

            foreach (var order in orders)
            {
                var partner = partners.GetValueOrDefault(order.PartnerN ?? 0);
                var receipts = byOrder[order.N].ToArray();
                var recipient = receipts.FirstOrDefault()?.Partner;
                var customer = recipient != null
                    ? ReportBuyer.For(recipient.N, recipient.CompanyPartnerN, retail, recipient.SiteName, null, false)
                    : ReportBuyer.For(order.PartnerN, partner?.CompanyPartnerN, retail, partner?.SiteName,
                        order.ContactName, order.HasPhone);
                var account = new ReportAccount(month, order, customer, sales[order.N].ToArray(), bills[order.N].ToArray(),
                    advanceBills[order.N].ToArray(), notes[order.N].ToArray(), history[order.N].ToArray(), closed, legacy);
                var entries = payments[order.N].ToArray();
                var disputed = account.ReviewPayments(entries);
                var rowsForOrder = account.Build(receipts, entries).ToArray();
                if (disputed.Length > 0)
                {
                    var fingerprint = DepositFingerprint(company.N, month, order, entries, sales[order.N],
                        history[order.N], rowsForOrder);
                    var last = latest.GetValueOrDefault(order.N);
                    var resolved = last is { Reopened: false } && last.Fingerprint == fingerprint;
                    if (resolved)
                    {
                        var decision = Decision(last!);
                        var reviewed = account.Build(receipts, entries, decision).ToArray();
                        resolved = CoversCorrections(disputed, reviewed, decision);
                        if (resolved) rowsForOrder = reviewed;
                    }
                    reviews.Add(new(order.N, last?.N ?? 0, resolved, disputed.Length,
                        -disputed.Sum(p => Cents(p.Amount)), fingerprint));
                    if (reviewOrderN == order.N)
                    {
                        var errors = new DepositResolution(disputed.Select(p => p.N).ToHashSet(), [], null);
                        var preview = account.Build(receipts, entries, errors).ToArray();
                        context = ReviewContext(entries, disputed, history[order.N], preview,
                            CoversCorrections(disputed, preview, errors));
                    }
                }
                report.AddRange(rowsForOrder);
            }
        }
        foreach (var doc in byOrder[null])
            report.Add(ReportAccount.Receipt(doc, new("unknown", "Без поръчка"), null) with
                { Reason = "Разписка без връзка към поръчка", Review = true });

        var data = new SalesReportData(company.N, company.SiteName, company.RegistrationNumber ?? "", company.VatNumber,
            string.Join(", ", new[] { company.City, company.Address }.Where(s => !string.IsNullOrWhiteSpace(s))),
            Month(month), through, report.OrderBy(d => d.Day).ThenBy(d => d.Type == "deduct").ThenBy(d => d.Order)
                .ThenBy(d => d.Key, StringComparer.Ordinal).ToArray());
        data = data with { DepositReviews = reviews.OrderBy(r => r.OrderN).ToArray(), ReviewContext = context };
        return data with { Version = Fingerprint(data) };
    }
}
