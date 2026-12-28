using Algara.Data.Models;
using Algara.Web.Services.Payments;
using Algara.Web.ViewModels.Admin;
using Microsoft.EntityFrameworkCore;

namespace Algara.Web.Services.Warehouse;

public sealed partial class SalesQueries
{
    public async Task<HashSet<int>> CreditableReceiptsAsync(InvoicePreview invoice, CancellationToken ct)
    {
        if (await WarehouseCutover.ActiveCompanyAsync(db, ct) != invoice.CompanyN) return [];
        var ids = invoice.Parts.Select(p => p.Receipt.N).ToArray();
        var sales = await Documents(invoice.CompanyN).Where(d => ids.Contains(d.N) && d.DocumentTypeN == DocumentType.Receipt)
            .Include(d => d.Items).ToListAsync(ct);
        var credits = (await db.DocumentItems.AsNoTracking().Where(i => i.Document.SourceDocumentN.HasValue &&
            ids.Contains(i.Document.SourceDocumentN.Value) && i.Document.DocumentTypeN == DocumentType.Credit &&
            i.Document.Direction == DocumentDirection.Outgoing)
            .Select(i => new { Source = i.Document.SourceDocumentN!.Value, Item = i }).ToListAsync(ct))
            .ToLookup(i => i.Source, i => i.Item);
        var increases = await IncreasesAsync(ids, ct);
        return sales.Where(d => SaleRules.Remaining(d.Items, credits[d.N], increases).Count > 0).Select(d => d.N).ToHashSet();
    }

    // A named receipt can be issued at handover without changing the order's
    // retail contact. A firm already linked to the order must still match.
    private IQueryable<Document> CompanySales(int companyN)
    {
        var customers = Customers(companyN).Where(p => p.CompanyPartnerN != null);
        return Documents(companyN).Where(d => d.DocumentTypeN == DocumentType.Receipt &&
            d.OrderN.HasValue && !d.Items.Any(i => i.IsCatalogueIssue) &&
            customers.Any(p => p.N == d.PartnerN) &&
            db.Orders.Any(o => o.N == d.OrderN && (o.PartnerN == null ||
                db.Partners.Any(p => p.N == o.PartnerN && p.CompanyPartnerN == null) ||
                customers.Any(p => p.N == o.PartnerN && p.CompanyPartnerN == d.Partner!.CompanyPartnerN))));
    }

    // New reports reserve whole selected documents. Legacy reports may identify a
    // receipt only through its items. Reviewed exclusions have no source links.
    private IQueryable<Document> Reported(int companyN) =>
        Documents(companyN).Where(d =>
            db.SalesReportSources.Any(s => s.DocumentN == d.N && s.Report.CompanyN == companyN) ||
            d.Items.Any(item => db.InvoiceItems.Any(line =>
                line.DocumentItemN == item.N && line.Invoice.CompanyN == companyN &&
                line.Invoice.InvoiceTypeN == InvoiceType.SalesReport &&
                (line.Invoice.Status == "Issued" || line.Invoice.Status == "Closed"))));

    public async Task<CombinedInvoicePage?> CombinedPickerAsync(int? recipientN, int? receiptN,
        int[] selected, int? methodN, CancellationToken ct)
    {
        if (await CompanyAsync(ct) is not { } company ||
            await WarehouseCutover.ActiveCompanyAsync(db, ct) != company.N) return null;
        var sales = CompanySales(company.N);
        var firms = await Customers(company.N).Where(p => p.CompanyPartnerN == p.N &&
                sales.Any(d => d.Partner!.CompanyPartnerN == p.N))
            .OrderBy(p => p.SiteName).ThenBy(p => p.N)
            .Select(p => new { p.N, p.SiteName, p.RegistrationNumber, p.Code })
            .ToListAsync(ct);
        var companies = firms.Select(p => new WarehouseOption(p.N,
            p.SiteName + " · " + (string.IsNullOrWhiteSpace(p.RegistrationNumber) ? p.Code : p.RegistrationNumber))).ToList();
        string? warning = null;
        if (receiptN is int anchor)
        {
            recipientN = await sales.Where(d => d.N == anchor).Select(d => d.Partner!.CompanyPartnerN)
                .SingleOrDefaultAsync(ct);
            selected = [anchor];
            if (recipientN == null) warning = "Разписката трябва да е свързана с фирма или неин обект.";
        }
        if (!companies.Any(p => p.N == recipientN))
            return new(companies, null, [], [], [], [], null, warning);
        var reported = Reported(company.N);
        var excluded = await sales.Where(d => d.Partner!.CompanyPartnerN == recipientN)
            .Select(d => new
            {
                d.N, d.Number, d.OrderN, d.DocumentDate,
                Report = reported.Any(r => r.N == d.N) || db.ActiveInvoiceReceipts.Any(r =>
                    r.DocumentN == d.N && r.Invoice.InvoiceTypeN == InvoiceType.SalesReport),
                Invoice = db.ActiveInvoiceReceipts.Any(r => r.DocumentN == d.N),
                Reduced = db.Orders.Any(o => o.N == d.OrderN && o.TotalAmount <= o.CreditedAmount)
            }).Where(d => d.Report || d.Invoice || d.Reduced)
            .OrderByDescending(d => d.DocumentDate).ThenByDescending(d => d.N).Take(50)
            .Select(d => new CombinedExcluded(d.N, d.Number, d.OrderN!.Value, d.DocumentDate,
                d.Report ? "В приключен отчет" : d.Invoice ? "Вече фактурирана" : "Изцяло кредитирана")).ToListAsync(ct);
        var rows = await CombinedRowsAsync(company, recipientN!.Value, null, ct);
        var selection = selected.Intersect(rows.Where(r => r.Blocked == null).Select(r => r.Draft.Receipt.N)).ToArray();
        if (selection.Length != selected.Length) warning = "Част от избраните разписки вече не са достъпни. Прегледайте списъка.";
        return new(companies, recipientN, rows, excluded, rows.FirstOrDefault()?.Draft.Methods ?? [],
            selection, methodN, warning);
    }

    public async Task<(InvoicePreview? Draft, string? Error)> CombinedDraftAsync(int recipientN,
        CombinedSelection selection, int? methodN, CancellationToken ct)
    {
        if (!selection.IsValid || await CompanyAsync(ct) is not { } company ||
            await WarehouseCutover.ActiveCompanyAsync(db, ct) != company.N)
            return (null, "Проверете фирмата и избраните разписки.");
        var rows = await CombinedRowsAsync(company, recipientN, selection.ReceiptNs, ct);
        return CombinedInvoice.Prepare(recipientN, selection, methodN, rows);
    }

    // Use the very same projection for selection, preview and transactional revalidation.
    private async Task<List<CombinedCandidate>> CombinedRowsAsync(Partner company, int recipientN,
        int[]? ids, CancellationToken ct)
    {
        var recipient = await RecipientAsync(company.N, recipientN, ct);
        if (recipient == null || recipient.CompanyPartnerN != recipient.N) return [];
        var eligible = AvailableReceipts(company.N, CompanySales(company.N))
            .Where(d => d.Partner!.CompanyPartnerN == recipientN);
        if (ids != null) eligible = eligible.Where(d => ids.Contains(d.N));
        var documents = await eligible.Include(d => d.Items)
            .OrderByDescending(d => d.DocumentDate).ThenByDescending(d => d.N).ToListAsync(ct);
        if (documents.Count == 0) return [];
        var buyers = documents.Select(d => d.PartnerN!.Value).Distinct().ToArray();
        var sites = await Customers(company.N).Where(p => buyers.Contains(p.N))
            .ToDictionaryAsync(p => p.N, p => p.SiteName, ct);
        var receiptNs = documents.Select(d => d.N).ToArray();
        var orderNs = documents.Select(d => d.OrderN!.Value).ToArray();
        var credits = (await Documents(company.N).Where(d => d.DocumentTypeN == DocumentType.Credit &&
                d.SourceDocumentN.HasValue && receiptNs.Contains(d.SourceDocumentN.Value))
            .Include(d => d.Items).OrderBy(d => d.N).ToListAsync(ct)).ToLookup(d => d.SourceDocumentN!.Value);
        var outstanding = UnsettledDepositOrders(db.SalesReportSources);
        var orders = await db.Orders.Where(o => orderNs.Contains(o.N)).Select(o => new
        {
            o.N, o.TotalAmount, o.CreditedAmount, o.PaymentDueOn,
            ReportedDeposit = outstanding.Contains(o.N),
            Paid = o.Payments.Sum(p => (decimal?)p.Amount) ?? 0m,
            OtherIssuer = db.InvoiceAdvances.Any(a => a.OrderN == o.N && a.Invoice.CompanyN != company.N),
            Transfers = o.Payments.Any(p => p.Kind == PaymentEntryKind.Allocation && p.CombinedInvoiceN == null)
        }).ToDictionaryAsync(o => o.N, ct);
        var advances = (await InvoicedAdvancesAsync(company.N, orderNs, ct)).ToLookup(a => a.OrderN);
        var payments = (await EarlierPayments().Where(p => orderNs.Contains(p.OrderN)).OrderBy(p => p.N)
            .Select(p => new { p.RecordedAtUtc, p.SubmissionId,
                Entry = new EarlierEntry(p.N, p.OrderN, p.PaidOn, p.Kind, p.Amount, p.ReversesN) })
            .ToListAsync(ct)).ToLookup(p => p.Entry.OrderN);
        var methods = await db.PaymentMethods.Where(m => m.IsActive).OrderBy(m => m.N)
            .Select(m => new WarehouseOption(m.N, m.Name)).ToListAsync(ct);
        var today = PaymentRules.Today(clock);
        var last = await LastInvoiceNumberAsync(company.N, ct);
        var rows = new List<CombinedCandidate>();
        foreach (var d in documents)
        {
            var n = d.OrderN!.Value;
            if (!sites.TryGetValue(d.PartnerN!.Value, out var site) || !orders.TryGetValue(n, out var order)) continue;
            var prior = advances[n].ToList();
            var adjustments = credits[d.N];
            var totals = InvoiceDraftTotals.Calculate(d.Items, adjustments.SelectMany(c => c.Items));
            var conflict = totals.Total != order.TotalAmount - order.CreditedAmount || totals.Total <= 0 ||
                d.TotalAmount != order.TotalAmount || adjustments.Sum(c => c.TotalAmount) != order.CreditedAmount
                ? "Проверете стойността на разписката и корекциите по поръчката."
                : order.ReportedDeposit ? ReportedDepositConflict
                : AdvanceConflict(prior, recipient, order.OtherIssuer,
                    order.Transfers && await AllocationConflictAsync(n, prior.Count > 0, ct), false);
            var unbilled = Unbilled(payments[n].Where(p => (!d.HandoverOn.HasValue || p.Entry.PaidOn <= d.HandoverOn) &&
                p.RecordedAtUtc <= (d.OriginalCreatedAtUtc ?? d.CreatedAtUtc) &&
                p.SubmissionId != (d.OriginalSubmissionId ?? d.SubmissionId)).Select(p => p.Entry), prior);
            var deductions = prior.Select(a => a.Deduction).ToArray();
            var method = methods.FirstOrDefault(m => m.N == d.PayType);
            var draft = new InvoicePreview
            {
                CompanyN = company.N, Issuer = InvoiceParty.From(company), InvoiceDate = today, LastNumber = last,
                Recipient = InvoiceParty.From(recipient), RecipientN = recipientN, BillingPartnerN = recipientN,
                Receipt = new(d.N, n, d.Number, d.DocumentDate, d.DepositAtIssue), Store = Party(d.IssuerSnapshot, true),
                DueOn = totals.Total > order.Paid ? order.PaymentDueOn ?? d.DueOn : null,
                CreditNumbers = adjustments.Select(c => c.Number).ToArray(), Conflict = conflict,
                Methods = methods, MethodN = method?.N, PaymentMethod = method?.Name,
                Totals = totals.Deduct(deductions), Deductions = deductions, UnbilledPayments = unbilled
            };
            // The common method and unbilled deposit answers are supplied by the operator.
            var reason = InvoiceIssuance.BlockReason(draft with { NoExternalAdvance = true,
                MethodN = methods.FirstOrDefault()?.N, PaymentMethod = methods.FirstOrDefault()?.Name });
            rows.Add(new(draft, site, order.Paid, reason));
        }
        return rows;
    }
}
