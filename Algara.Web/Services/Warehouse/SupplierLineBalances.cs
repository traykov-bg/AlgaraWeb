using Algara.Data.Data;
using Algara.Data.Models;
using Algara.Web.ViewModels.Admin;
using Microsoft.EntityFrameworkCore;

namespace Algara.Web.Services.Warehouse;

// A return before billing consumes the delivery remainder. A return after billing
// consumes only its original invoice line, even while the supplier note is pending.
internal static class SupplierLineBalances
{
    internal sealed class Usage
    {
        public int ItemN { get; set; }
        public int Quantity { get; set; }
        public int Returned { get; set; }
        public decimal Net { get; set; }
        public decimal Vat { get; set; }
    }

    internal static IQueryable<InvoiceItem> Billed(ShopDbContext db, int companyN) =>
        db.InvoiceItems.AsNoTracking().Where(i => i.Invoice.Direction == DocumentDirection.Incoming &&
            i.Invoice.CompanyN == companyN && i.Invoice.InvoiceTypeN == InvoiceType.Sale &&
            i.Invoice.Status == "Received" && !i.IsCancelled && i.DocumentItemN.HasValue);

    private static IQueryable<SupplierReturnLine> Returns(ShopDbContext db, int companyN) =>
        db.SupplierReturnLines.AsNoTracking().Where(r => !r.DocumentItem.Document.IsCancelled &&
            r.DocumentItem.Document.Store.Partner.CompanyPartnerN == companyN &&
            r.DocumentItem.Document.Direction == DocumentDirection.Incoming &&
            r.DocumentItem.Document.DocumentTypeN == DocumentType.Credit);

    internal static IQueryable<Usage> Used(ShopDbContext db, int companyN) =>
        Billed(db, companyN).Select(i => new Usage
        {
            ItemN = i.DocumentItemN!.Value, Quantity = i.Quantity, Returned = 0, Net = i.NetAmount, Vat = i.VatAmount
        }).Concat(Returns(db, companyN).Where(r => r.InvoiceItemN == null).Select(r => new Usage
        {
            ItemN = r.DocumentItem.SourceDocumentItemN!.Value, Quantity = -r.DocumentItem.Quantity,
            Returned = -r.DocumentItem.Quantity, Net = r.NetAmount, Vat = r.VatAmount
        }));

    internal static Task<Dictionary<int, Usage>> UsedAsync(ShopDbContext db, int companyN, int[] keys, CancellationToken ct) =>
        Used(db, companyN).Where(i => keys.Contains(i.ItemN)).GroupBy(i => i.ItemN).Select(g => new Usage
        {
            ItemN = g.Key, Quantity = g.Sum(r => r.Quantity), Returned = g.Sum(r => r.Returned),
            Net = g.Sum(r => r.Net), Vat = g.Sum(r => r.Vat)
        }).ToDictionaryAsync(i => i.ItemN, ct);

    internal static bool Valid(SupplierInvoiceSource s) =>
        s.Remaining >= 0 && s.Net >= 0 && s.Vat >= 0 && (s.Remaining != 0 || s.Net + s.Vat == 0);

    internal static SupplierInvoiceSource Unbilled(Document doc, DocumentItem row, decimal gross, Usage? used)
    {
        var net = row.StockValue!.Value;
        return new(row.N, row.Name, doc.N, doc.Number, doc.Store.Partner.SiteName, row.Quantity,
            row.Quantity - (used?.Quantity ?? 0), net - (used?.Net ?? 0m), gross - net - (used?.Vat ?? 0m),
            row.VatRate, net, gross - net) { Returned = used?.Returned ?? 0 };
    }

    // Only the price notes change the starting amount. Linked return notes are documentary.
    internal static async Task<Dictionary<int, SupplierInvoiceSource>> BilledAsync(ShopDbContext db, int companyN,
        List<InvoiceItem> items, int? returnN, CancellationToken ct)
    {
        var ids = items.Select(i => i.N).ToArray();
        var returns = await Returns(db, companyN).Where(r => r.InvoiceItemN != null &&
                ids.Contains(r.InvoiceItemN.Value) && (returnN == null || r.DocumentItem.DocumentN == returnN))
            .GroupBy(r => r.InvoiceItemN!.Value)
            .Select(g => new { N = g.Key, Qty = g.Sum(r => -r.DocumentItem.Quantity),
                Net = g.Sum(r => r.NetAmount), Vat = g.Sum(r => r.VatAmount) }).ToDictionaryAsync(r => r.N, ct);
        var prices = await db.InvoiceItems.AsNoTracking().Where(i => i.SourceInvoiceItemN != null &&
                ids.Contains(i.SourceInvoiceItemN.Value) && i.Invoice.Supplier!.SourceInvoiceN != null &&
                i.Invoice.Supplier.ReturnDocumentN == null && i.Invoice.CompanyN == companyN &&
                i.Invoice.Direction == DocumentDirection.Incoming && i.Invoice.Status == "Received")
            .GroupBy(i => i.SourceInvoiceItemN!.Value)
            .Select(g => new { N = g.Key, Net = g.Sum(i => i.NetAmount), Vat = g.Sum(i => i.VatAmount) })
            .ToDictionaryAsync(i => i.N, ct);
        var result = new Dictionary<int, SupplierInvoiceSource>();
        foreach (var item in items)
        {
            var change = prices.GetValueOrDefault(item.N);
            var prior = returns.GetValueOrDefault(item.N);
            if (returnN.HasValue && (prior == null || prior.Net + prior.Vat == 0)) continue;
            var qty = prior?.Qty ?? 0;
            var net = prior?.Net ?? 0m;
            var vat = prior?.Vat ?? 0m;
            result[item.N] = new(item.N, item.Name, null, null, null, item.Quantity,
                returnN.HasValue ? qty : item.Quantity - qty,
                returnN.HasValue ? net : item.NetAmount + (change?.Net ?? 0m) - net,
                returnN.HasValue ? vat : item.VatAmount + (change?.Vat ?? 0m) - vat,
                item.VatRate, item.NetAmount, item.VatAmount) { Returned = qty };
        }
        return result;
    }
}
