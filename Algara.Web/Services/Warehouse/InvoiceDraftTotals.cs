using Algara.Data.Models;
using Algara.Web.ViewModels.Admin;

namespace Algara.Web.Services.Warehouse;

public sealed record InvoiceDraftLine(DocumentItem Item, int Quantity, decimal UnitNet, decimal Discount,
    bool Adjusted, decimal Net, decimal Vat, decimal Total);

public sealed record InvoiceDraftTotals(List<InvoiceDraftLine> Lines, decimal Net, decimal Vat, decimal Total)
{
    public static InvoiceDraftTotals ForAdvance(decimal gross)
    {
        var net = decimal.Round(gross / 1.20m, 2, MidpointRounding.AwayFromZero);
        return new([], net, gross - net, gross);
    }

    // Subtract the amounts actually printed, including each advance's rounding.
    public InvoiceDraftTotals Deduct(AdvanceDeduction[] advances) => new(Lines,
        Net - advances.Sum(a => a.RemainingNet), Vat - advances.Sum(a => a.RemainingVat),
        Total - advances.Sum(a => a.RemainingTotal));

    public static InvoiceDraftTotals Calculate(IEnumerable<DocumentItem> original, IEnumerable<DocumentItem> credits)
    {
        var source = original.OrderBy(i => i.N).ToArray();
        if (source.Any(i => i.VatRate is not (0m or 20m) || i.Quantity is 0 or int.MinValue ||
            i.UnitPrice < 0 || i.Discount is < 0 or > 100))
            throw new ArgumentOutOfRangeException(nameof(original));
        var corrections = credits.ToArray();
        var adjusted = corrections.Where(i => i.ValueOnly).Select(i => i.SourceDocumentItemN).ToHashSet();
        // New receipt lines share N = 0 until the receipt is saved. With no corrections
        // the line itself is the source, including repeated products and free services.
        var remaining = corrections.Length == 0 ? null : SaleRules.Remaining(source, corrections).ToDictionary(r => r.N);
        var lines = new List<InvoiceDraftLine>();
        foreach (var item in source)
        {
            // A free service is printable even though it has no credit option.
            CreditOption? rest = null;
            if (remaining != null && !remaining.TryGetValue(item.N, out rest) && !(item.IsService && item.SaleLineTotal == 0m))
                continue;
            var quantity = rest?.Quantity ?? item.Units;
            var total = rest?.Amount ?? item.SaleLineTotal;
            var reduced = adjusted.Contains(item.N);
            var unitNet = reduced
                ? total * 100m / (quantity * (100m + item.VatRate))
                : item.UnitPrice * 100m / (100m + item.VatRate);
            lines.Add(new(item, quantity, decimal.Round(unitNet, 6, MidpointRounding.AwayFromZero),
                reduced ? 0m : item.Discount, reduced, 0m, 0m, total));
        }

        return Allocate(lines);
    }

    internal static InvoiceDraftTotals Allocate(List<InvoiceDraftLine> lines)
    {
        // Allocate the tax basis from the exact remaining gross amounts. The display
        // price can be recurring. Source order breaks ties in the largest remainders.
        foreach (var rate in Enumerable.Range(0, lines.Count).GroupBy(i => lines[i].Item.VatRate))
        {
            var amounts = WarehouseValuation.Calculate(rate.Select(i => new DocumentItem
            {
                Quantity = 1, UnitPrice = lines[i].Total, UnitPriceIncludesVat = true, VatRate = rate.Key
            }).ToArray());
            var index = 0;
            foreach (var i in rate)
            {
                var net = amounts.NetByLine[index++];
                lines[i] = lines[i] with { Net = net, Vat = lines[i].Total - net };
            }
        }
        var basis = lines.Sum(line => line.Net);
        var gross = lines.Sum(line => line.Total);
        return new(lines, basis, gross - basis, gross);
    }
}
