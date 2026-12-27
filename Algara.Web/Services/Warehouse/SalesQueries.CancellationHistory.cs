using Algara.Data.Models;
using Algara.Web.ViewModels.Admin;
using Microsoft.EntityFrameworkCore;

namespace Algara.Web.Services.Warehouse;

public sealed partial class SalesQueries
{
    // An invoice can be a replacement itself and may later have been replaced again.
    // The document header shows the adjacent links. The history follows the entire chain.
    private IQueryable<InvoiceCancellation> CancellationEvents(int companyN) =>
        db.InvoiceCancellations.AsNoTracking().Where(c =>
            c.Invoice.CompanyN == companyN && c.Invoice.Direction == DocumentDirection.Outgoing &&
            c.Invoice.Status == "Cancelled" &&
            (c.ReplacementN == null || c.Replacement!.CompanyN == companyN) &&
            (c.RetainedN == null || c.Retained!.CompanyN == companyN));

    public async Task<CancellationContext?> CancellationContextAsync(int invoiceN, int? documentN, CancellationToken ct)
    {
        if (await CompanyAsync(ct) is not { } company) return null;
        var events = CancellationEvents(company.N);
        var invoice = await db.Invoices.AsNoTracking().Where(i => i.N == invoiceN && i.CompanyN == company.N &&
                i.Direction == DocumentDirection.Outgoing && (i.Status == "Issued" || i.Status == "Cancelled") &&
                (i.InvoiceTypeN == InvoiceType.Sale || i.InvoiceTypeN == InvoiceType.Advance ||
                 i.InvoiceTypeN == InvoiceType.Credit || i.InvoiceTypeN == InvoiceType.Debit))
            .Select(i => new
            {
                Cancelled = i.Status == "Cancelled",
                Original = events.Where(c => c.ReplacementN == i.N)
                    .Select(c => new WarehouseOption(c.InvoiceN, c.Invoice.Number)).FirstOrDefault(),
                Replacement = events.Where(c => c.InvoiceN == i.N && c.ReplacementN.HasValue)
                    .Select(c => new WarehouseOption(c.ReplacementN!.Value, c.Replacement!.Number)).FirstOrDefault(),
                Retained = events.Where(c => c.InvoiceN == i.N && c.RetainedN.HasValue)
                    .Select(c => new WarehouseOption(c.RetainedN!.Value, c.Retained!.Number)).FirstOrDefault(),
                Kept = events.Any(c => c.RetainedN == i.N)
            }).SingleOrDefaultAsync(ct);
        if (invoice == null) return null;

        WarehouseOption? previous = null, next = null;
        if (documentN is int n)
        {
            var links = await db.ReceiptReplacements.AsNoTracking().Where(r =>
                    (r.DocumentN == n || r.ReplacementN == n) && r.Cancellation.Invoice.CompanyN == company.N &&
                    r.Document.Store.Partner.CompanyPartnerN == company.N &&
                    r.Replacement.Store.Partner.CompanyPartnerN == company.N)
                .Select(r => new { r.DocumentN, r.Document.Number, r.ReplacementN, NewNumber = r.Replacement.Number,
                    ReplacementCancelled = r.Replacement.IsCancelled })
                .ToListAsync(ct);
            foreach (var link in links)
            {
                if (link.ReplacementN == n) previous = new(link.DocumentN, link.Number);
                if (link.DocumentN == n && !link.ReplacementCancelled) next = new(link.ReplacementN, link.NewNumber);
            }
        }
        var history = invoice.Cancelled || invoice.Original != null || invoice.Kept || previous != null || next != null;
        return new(invoiceN, invoice.Cancelled, !invoice.Cancelled, history, invoice.Original, invoice.Replacement,
            invoice.Retained, previous, next);
    }

    public async Task<CancellationHistoryPage?> CancellationHistoryAsync(int invoiceN, CancellationToken ct)
    {
        if (await CompanyAsync(ct) is not { } company) return null;
        var events = CancellationEvents(company.N);
        var records = new Dictionary<int, InvoiceCancellation>();
        var seen = new HashSet<int> { invoiceN };
        var pending = new[] { invoiceN };
        // Include a retained document and all the duplicates pointing to it. Never follow a
        // commercial link (an advance, a credit note or an order) into a different history.
        while (pending.Length > 0)
        {
            var batch = await events.Where(c => pending.Contains(c.InvoiceN) ||
                    c.ReplacementN.HasValue && pending.Contains(c.ReplacementN.Value) ||
                    c.RetainedN.HasValue && pending.Contains(c.RetainedN.Value)).ToListAsync(ct);
            var next = new List<int>();
            foreach (var e in batch)
            {
                if (!records.TryAdd(e.InvoiceN, e)) continue;
                if (seen.Add(e.InvoiceN)) next.Add(e.InvoiceN);
                if ((e.ReplacementN ?? e.RetainedN) is int target && seen.Add(target)) next.Add(target);
            }
            pending = next.ToArray();
        }
        if (records.Count == 0) return null;
        var history = await CancellationRecordsAsync(company.N, records.Values, ct);
        return history == null ? null : new(invoiceN, history);
    }

    public async Task<CancellationRecord?> CancellationProtocolAsync(int invoiceN, CancellationToken ct)
    {
        if (await CompanyAsync(ct) is not { } company) return null;
        var entry = await CancellationEvents(company.N).SingleOrDefaultAsync(c =>
            c.InvoiceN == invoiceN && c.InJournal && c.ReplacementN != null, ct);
        if (entry == null) return null;
        return (await CancellationRecordsAsync(company.N, [entry], ct))?.Single();
    }

    private async Task<List<CancellationRecord>?> CancellationRecordsAsync(int companyN,
        IReadOnlyCollection<InvoiceCancellation> events, CancellationToken ct)
    {
        var ids = events.SelectMany(e => new int?[] { e.InvoiceN, e.ReplacementN, e.RetainedN })
            .OfType<int>().Distinct().ToArray();
        var invoices = await db.Invoices.AsNoTracking().Where(i => ids.Contains(i.N) && i.CompanyN == companyN &&
                i.Direction == DocumentDirection.Outgoing)
            .Include(i => i.Details).Include(i => i.Items).ThenInclude(l => l.Details)
            .Include(i => i.Receipts).ThenInclude(r => r.Document)
            .Include(i => i.Standalone).ThenInclude(s => s!.Receipt)
            .AsSplitQuery().ToDictionaryAsync(i => i.N, ct);
        if (invoices.Count != ids.Length) return null;
        var links = await db.ReceiptReplacements.AsNoTracking().Where(r => ids.Contains(r.InvoiceN) &&
                r.Cancellation.Invoice.CompanyN == companyN)
            .Select(r => new { r.DocumentN, r.InvoiceN, r.ReplacementN, r.Replacement.Number, r.Replacement.IsCancelled })
            .ToDictionaryAsync(r => r.DocumentN, ct);

        var rows = new List<CancellationRecord>();
        foreach (var e in events.OrderByDescending(c => c.CreatedAtUtc).ThenByDescending(c => c.InvoiceN))
        {
            var original = invoices[e.InvoiceN];
            var documents = original.Receipts.Select(r => r.Document).ToList();
            if (original.Standalone?.Receipt is { } own) documents.Add(own);
            var receipts = documents.OrderBy(d => d.N).Select(d =>
            {
                // A receipt retained at one step may have been replaced at a later step.
                var replacement = links.GetValueOrDefault(d.N);
                if (replacement?.InvoiceN != original.N) replacement = null;
                return new CancellationReceipt(d.N, d.Number, d.PostedOn, d.OrderN, Party(d.IssuerSnapshot, true),
                    Party(d.PartnerSnapshot, true), d.TotalAmount, replacement?.Number, replacement?.ReplacementN)
                {
                    IsCancelled = d.IsCancelled, ReplacementCancelled = replacement?.IsCancelled == true
                };
            }).ToList();
            rows.Add(new(DescribeInvoice(original),
                e.ReplacementN is int replacementN ? DescribeInvoice(invoices[replacementN]) : null,
                e.RetainedN is int retainedN ? DescribeInvoice(invoices[retainedN]) : null,
                Party(original.IssuerSnapshot), e.Reason, e.Kind, e.ActedOn, e.ActorName, e.InJournal, receipts));
        }
        return rows;
    }
}
