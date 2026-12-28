using Algara.Data.Data;
using Algara.Data.Models;
using Algara.Web.Services.Warehouse;
using Algara.Web.ViewModels;
using Algara.Web.ViewModels.Admin;
using Microsoft.EntityFrameworkCore;

namespace Algara.Web.Services.Checkout;

// Keep the scope in SQL for the profile, direct links and repeat prints alike.
// In particular, filtering by the current page before checking all the sources
// of a combined invoice would disclose it to customers of a single site.
public sealed class CustomerDocumentAccess(ShopDbContext db, int userN, bool canUseSites)
{
    internal IQueryable<Document> Receipts()
    {
        var orders = CustomerOrderAccess.OrdersForDetails(db, userN, canUseSites);
        var sites = CustomerOrderAccess.SiteMemberships(db).Where(l => l.UserN == userN);
        var retail = RetailPartnerRegistry.Assigned(db);

        return db.ActiveDocuments.AsNoTracking().Where(d =>
            d.Direction == DocumentDirection.Outgoing && d.DocumentTypeN == DocumentType.Receipt &&
            d.StandaloneInvoiceN == null && d.OrderN != null &&
            orders.Any(o => o.N == d.OrderN &&
                ((d.PartnerN == o.PartnerN &&
                  (d.PartnerN == null || d.Partner!.CompanyPartnerN == null ||
                   canUseSites && sites.Any(l => l.PartnerN == d.PartnerN))) ||
                 // A personal order may have been handed over to the retail
                 // placeholder. A different named buyer is never inferred.
                 (o.UserN == userN && retail.Any(p => p.N == d.PartnerN && p.CompanyPartnerN == null) &&
                  (o.PartnerN == null || db.Partners.Any(p => p.N == o.PartnerN && p.CompanyPartnerN == null))))));
    }

    internal IQueryable<Invoice> Invoices()
    {
        var receipts = Receipts();
        return db.Invoices.AsNoTracking().Where(i =>
            i.Direction == DocumentDirection.Outgoing && i.InvoiceTypeN == InvoiceType.Sale &&
            i.Status == "Issued" && i.Receipts.Any() &&
            !i.Receipts.Any(r => r.IsCancelled || r.ExternalFile != null ||
                !receipts.Any(d => d.N == r.DocumentN && d.OrderN == r.OrderN &&
                    d.Store.Partner.CompanyPartnerN == i.CompanyN && d.PartnerN != null &&
                    (d.Partner!.CompanyPartnerN ?? d.PartnerN) == i.PartnerN)));
    }

    public async Task<List<ProfileDocumentLink>> LinksAsync(int[] orders, CancellationToken ct)
    {
        if (orders.Length == 0) return [];
        var result = await Receipts().Where(d => orders.Contains(d.OrderN!.Value))
            .Select(d => new ProfileDocumentLink(d.OrderN!.Value, d.N, d.Number, d.TotalAmount, false, false))
            .ToListAsync(ct);
        if (result.Count == 0) return result;
        var invoices = await (from i in Invoices()
                              from r in i.Receipts
                              where orders.Contains(r.OrderN)
                              select new ProfileDocumentLink(r.OrderN, i.N, i.Number, i.TotalAmount, true,
                                  i.Receipts.Count > 1)).ToListAsync(ct);
        result.AddRange(invoices);
        return result;
    }

    public async Task<SalesDocumentPage?> ReceiptAsync(int n, CancellationToken ct)
    {
        // Never send warehouse values, operational notes or private
        // fabrication instructions to the profile or its shared printout.
        var sale = await Receipts().Where(d => d.N == n).Select(d => new Document
        {
            N = d.N, DocumentTypeN = d.DocumentTypeN, Number = d.Number, DocumentDate = d.DocumentDate, HandoverOn = d.HandoverOn,
            OrderN = d.OrderN, IssuerSnapshot = d.IssuerSnapshot, PartnerSnapshot = d.PartnerSnapshot,
            NetAmount = d.NetAmount, VatAmount = d.VatAmount, TotalAmount = d.TotalAmount,
            PaidAtIssue = d.PaidAtIssue, DepositAtIssue = d.DepositAtIssue, DueAtIssue = d.DueAtIssue,
            PaymentMethod = d.PaymentMethod, DueOn = d.DueOn, CreatedByName = d.CreatedByName,
            Items = d.Items.OrderBy(l => l.N).Select(l => new DocumentItem
            {
                Name = l.Name, Sku = l.Sku, Unit = l.Unit, Quantity = l.Quantity,
                UnitPrice = l.UnitPrice, Discount = l.Discount
            }).ToList()
        }).SingleOrDefaultAsync(ct);
        return sale == null ? null : SalesQueries.Describe(sale, sale.PaidAtIssue, sale.DueAtIssue, 0, null);
    }

    public async Task<InvoicePreview?> InvoiceAsync(int n, CancellationToken ct)
    {
        var invoice = await Invoices().Include(i => i.Receipts).ThenInclude(r => r.Document)
            .Include(i => i.Items).ThenInclude(l => l.Details)
            .Include(i => i.Items).ThenInclude(l => l.SourceInvoiceItem).ThenInclude(l => l!.Invoice)
            .AsSplitQuery().SingleOrDefaultAsync(i => i.N == n, ct);
        if (invoice == null || invoice.Receipts.Count == 0 || invoice.Items.Count == 0) return null;
        foreach (var item in invoice.Items) item.Specification = null;
        return InvoiceIssuance.Read(invoice);
    }
}
