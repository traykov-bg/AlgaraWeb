using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using Algara.Data.Models;
using Algara.Identity.Authorization;
using Algara.Web.Services.Payments;
using Algara.Web.ViewModels.Admin;
using Microsoft.EntityFrameworkCore;

namespace Algara.Web.Services.Warehouse;

public sealed partial class WarehousePostingService
{
    public Task<(int InvoiceN, string? Error)> IssueStandaloneAsync(StandaloneInput input, string fingerprint,
        ClaimsPrincipal actor, CancellationToken ct) =>
        WriteCoreAsync<Invoice>(input.CompanyN, actor, ct, async p =>
        {
            if (input.SubmissionId == Guid.Empty) throw new Rejected(Stale);
            var prior = await db.Invoices.AsNoTracking().Include(i => i.History)
                .SingleOrDefaultAsync(i => i.SubmissionId == input.SubmissionId, ct);
            if (prior != null)
            {
                if (prior.Direction != DocumentDirection.Outgoing || prior.CompanyN != p.Company.N || prior.ActorId != p.ActorId ||
                    !prior.History.Any(h => h.Action == "StandaloneIssued" && h.Details != null &&
                        JsonSerializer.Deserialize<IssueAudit>(h.Details)?.Fingerprint == fingerprint))
                    throw new Rejected(Reused);
                return prior;
            }

            var form = await new SalesQueries(db, clock).StandaloneFormAsync(input, false, ct);
            var invoice = form?.Preview ?? throw new Rejected(form?.Error ?? Stale);
            if (invoice.InvoiceDate != p.Today || InvoiceIssuance.Fingerprint(invoice) != fingerprint)
                throw new Rejected(Stale);
            return await AddInvoiceAsync(invoice, input.SubmissionId, p, ct);
        }, i => i.N, orders: true, payment: false, salePermission: PermissionCatalog.Orders.ChangeStatus);

    private sealed record IssueAudit(string Fingerprint);

    private static string HandoverFingerprint(Document d) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            d.StandaloneInvoiceN, d.StoreN, d.DocumentDate, d.IssuerSnapshot, d.PartnerN, d.PartnerSnapshot,
            d.PayType, d.PaymentMethod, d.NetAmount, d.VatAmount, d.TotalAmount,
            Lines = d.Items.Select(i => new { i.SourceInvoiceItemN, i.ProductN, i.VariantN, i.Sku,
                i.Name, i.Specification, i.Quantity, i.UnitPrice, i.Discount, i.VatRate, i.Unit })
        })));

    private async Task<Document> PrepareHandoverAsync(StandalonePreview invoice, Partner company,
        int storeN, DateOnly day, CancellationToken ct)
    {
        if (invoice.Handover != null || invoice.Goods == 0 || invoice.InvoiceDate > day ||
            await WarehouseCutover.ActiveCompanyAsync(db, ct) != company.N)
            throw new Rejected("Проверете фактурата и дали стоките вече са предадени.");
        var site = await StoreAsync(storeN, company.N, ct);
        var increases = invoice.DebitedAmount == 0 ? new Dictionary<int, decimal>() :
            await db.InvoiceDebitLines.Where(l => l.LineType == InvoiceLineType.Debit && !l.IsService &&
                    l.SourceInvoiceItemN != null && l.SourceInvoiceItem!.InvoiceN == invoice.N &&
                    l.Invoice.CompanyN == company.N && l.Invoice.Direction == DocumentDirection.Outgoing &&
                    l.Invoice.InvoiceTypeN == InvoiceType.Debit &&
                    l.Invoice.Details!.SourceInvoiceN == invoice.N && l.Invoice.Details.DocumentN == null &&
                    l.Invoice.Status == "Issued")
                .GroupBy(l => l.SourceInvoiceItemN!.Value)
                .Select(g => new { ItemN = g.Key, Total = g.Sum(l => l.TotalAmount) })
                .ToDictionaryAsync(x => x.ItemN, x => x.Total, ct);
        var doc = StandaloneInvoiceRules.Handover(invoice, storeN, Snapshot(company, site), day, increases);
        if (doc.Items.Count == 0 || doc.Items.Any(i => i.SourceInvoiceItemN is not > 0 || i.ProductN <= 0) ||
            doc.TotalAmount != invoice.Totals.Lines.Where(l => !l.Item.IsService).Sum(l => l.Total) + increases.Values.Sum())
            throw new Rejected(Stale);
        return doc;
    }

    public async Task<HandoverRequest?> PreviewHandoverAsync(HandoverForm form, CancellationToken ct)
    {
        if (form.Error != null || form.StoreN is not int storeN) return null;
        try
        {
            var company = await new SalesQueries(db, clock).CompanyAsync(ct);
            if (company == null || company.N != form.Invoice.CompanyN) throw new Rejected(Stale);
            var doc = await PrepareHandoverAsync(form.Invoice, company, storeN, PaymentRules.Today(clock), ct);
            form.Receipt = SalesQueries.Describe(doc, form.Invoice.Paid, form.Invoice.Due, 0, null, form.Invoice.DebitedAmount);
            form.Receipt.Invoice = new(form.Invoice.N, form.Invoice.Number!);
            await CheckStockAsync(doc, company.N, clock.GetUtcNow().UtcDateTime, ct, form.Available);
            return new(Guid.NewGuid(), company.N, form.Invoice.N, storeN, HandoverFingerprint(doc));
        }
        catch (Rejected e) { form.Error = e.Message; return null; }
    }

    public Task<(int DocumentN, string? Error)> HandoverAsync(HandoverRequest request,
        ClaimsPrincipal actor, CancellationToken ct) =>
        WriteAsync(request.CompanyN, actor, ct, async p =>
        {
            if (request.SubmissionId == Guid.Empty) throw new Rejected(Stale);
            var existing = await db.Documents.AsNoTracking().Include(d => d.History)
                .SingleOrDefaultAsync(d => d.SubmissionId == request.SubmissionId, ct);
            if (existing != null)
            {
                if (existing.IsCancelled || existing.Direction != DocumentDirection.Outgoing || existing.CreatedById != p.ActorId || existing.StoreN != request.StoreN ||
                    existing.StandaloneInvoiceN != request.InvoiceN ||
                    !existing.History.Any(h => h.Action == "StandaloneHandover" &&
                        JsonSerializer.Deserialize<PostedDetails>(h.Details!)?.Request == request.Fingerprint))
                    throw new Rejected(Reused);
                return existing;
            }
            var invoice = await new SalesQueries(db, clock).StandaloneAsync(p.Company.N, request.InvoiceN, ct)
                ?? throw new Rejected(Stale);
            var doc = await PrepareHandoverAsync(invoice, p.Company, request.StoreN, p.Today, ct);
            if (HandoverFingerprint(doc) != request.Fingerprint) throw new Rejected(Stale);
            await CheckStockAsync(doc, p.Company.N, p.Now, ct);
            doc.SubmissionId = request.SubmissionId;
            doc.CreatedAtUtc = p.Now;
            doc.CreatedById = p.ActorId;
            doc.CreatedByName = p.ActorName;
            WithdrawSale(doc);
            await AssignNumbersAsync(doc, null, null, ct);
            Record(p, doc, "StandaloneHandover", new PostedDetails(request.Fingerprint, doc.Number, false));
            db.Documents.Add(doc);
            db.InvoiceHistory.Add(new InvoiceHistory
            {
                InvoiceN = invoice.N, Action = "StandaloneHandover", ActorId = p.ActorId, ActorName = p.ActorName,
                CreatedAtUtc = p.Now, Details = JsonSerializer.Serialize(new { doc.SubmissionId, doc.StoreN, doc.Number, doc.TotalAmount })
            });
            return doc;
        }, orders: true, salePermission: PermissionCatalog.Orders.Create, requireChangeStatus: true);
}
