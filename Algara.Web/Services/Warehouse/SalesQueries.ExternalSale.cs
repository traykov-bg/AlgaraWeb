using Algara.Data.Models;
using Algara.Web.ViewModels.Admin;
using Microsoft.EntityFrameworkCore;

namespace Algara.Web.Services.Warehouse;

public sealed partial class SalesQueries
{
    private static bool TryReadCredits(Document receipt, List<Document> credits, out ExternalSaleCredit[] result)
    {
        result = [];
        var lines = receipt.Items.ToDictionary(i => i.N);
        var numbers = new HashSet<string>();
        var rows = new List<ExternalSaleCredit>(credits.Count);
        foreach (var credit in credits)
        {
            if (credit.Direction != DocumentDirection.Outgoing || credit.StoreN != receipt.StoreN ||
                credit.OrderN != receipt.OrderN || credit.DocumentDate < receipt.DocumentDate ||
                string.IsNullOrWhiteSpace(credit.Number) || !numbers.Add(credit.Number) ||
                credit.Items.Count != 1 || credit.Items.Single() is not { SourceDocumentItemN: int id } item ||
                !lines.TryGetValue(id, out var source) || item.VatRate != source.VatRate ||
                !item.ValueOnly && source.IsService || item.Quantity < 1 ||
                credit.TotalAmount < 0 || credit.TotalAmount != item.SaleLineTotal)
                return false;
            rows.Add(new(credit.N, credit.Number, credit.DocumentDate, credit.Note, item));
        }
        result = rows.ToArray();
        return true;
    }

    private async Task<ExternalSaleInfo?> ExternalSaleInfoAsync(InvoicePreview sale, int invoiceN,
        DateTime created, CancellationToken ct)
    {
        var name = await db.ExternalSaleFiles.Where(f => f.InvoiceN == invoiceN && f.DocumentN == sale.Receipt.N)
            .Select(f => f.FileName).SingleOrDefaultAsync(ct);
        if (name == null) return null;

        // Only the correction list and the balance are current. All amounts on the invoice
        // itself continue to come from the stored snapshot.
        var receipt = await Documents(sale.CompanyN).Include(d => d.Items)
            .SingleAsync(d => d.N == sale.Receipt.N, ct);
        var credits = await Documents(sale.CompanyN).Where(d => d.SourceDocumentN == receipt.N &&
                d.DocumentTypeN == DocumentType.Credit)
            .Include(d => d.Items).OrderBy(d => d.N).ToListAsync(ct);
        var verified = TryReadCredits(receipt, credits, out var rows) &&
            rows.Count(c => sale.CreditNumbers.Contains(c.Number)) == sale.CreditNumbers.Length &&
            receipt.TotalAmount - rows.Where(c => sale.CreditNumbers.Contains(c.Number)).Sum(c => c.Amount) ==
                sale.Totals.Lines.Sum(l => l.Total);
        var balance = await db.Orders.Where(o => o.N == sale.OrderN)
            .Select(o => new { Total = o.TotalAmount + o.DebitedAmount - o.CreditedAmount, Paid = o.Payments.Sum(p => (decimal?)p.Amount) ?? 0m })
            .SingleAsync(ct);
        return new(invoiceN, name, created, rows, balance.Total, balance.Paid, receipt.TotalAmount, verified);
    }
}
