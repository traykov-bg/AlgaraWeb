using Algara.Data.Models;

namespace Algara.Web.Services.Warehouse;

public sealed record WarehouseAmounts(decimal Net, decimal Total, IReadOnlyList<decimal> NetByLine)
{
    public decimal Vat => Total - Net;
}

public sealed record WarehouseWithdrawal(decimal UnitPrice, decimal CarryingValue, decimal TransferValue)
{
    public decimal Revaluation => TransferValue - CarryingValue;
}

public static class WarehouseValuation
{
    // At 20% VAT the conversion is exactly 5/6 (gross to net) or 6/5 (net to gross).
    // Keep a common denominator until the document total, including mixed input modes.
    public static WarehouseAmounts Calculate(IReadOnlyList<DocumentItem> lines)
    {
        // A partial return consumes the actual cents left on the source line, including
        // prior price notes. Recomputing VAT from a rounded unit price can lose a cent.
        if (lines.Count > 0 && lines.All(l => l.SupplierReturn != null))
        {
            var amounts = lines.Select(l => l.SupplierReturn!.NetAmount).ToArray();
            return new(amounts.Sum(), amounts.Sum() + lines.Sum(l => l.SupplierReturn!.VatAmount), amounts);
        }
        var values = new decimal[lines.Count];
        var remainders = new decimal[lines.Count];
        decimal netSixths = 0, grossFifths = 0;
        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            if (line.VatRate is not (0m or 20m) || line.Discount is < 0 or > 100 ||
                line.UnitPrice < 0 || line.Quantity is 0 or int.MinValue)
                throw new ArgumentOutOfRangeException(nameof(lines));

            // Stock direction does not negate a document's amount. Supplier prices keep their
            // full precision, whereas the selling price is agreed per unit to the cent.
            var discounted = line.Document is { Direction: DocumentDirection.Outgoing,
                    DocumentTypeN: DocumentType.Receipt or DocumentType.Credit }
                ? line.SaleLineTotal
                : line.UnitPrice * line.Units * (100m - line.Discount) / 100m;
            var net = discounted * (line.UnitPriceIncludesVat && line.VatRate == 20m ? 5 : 6);
            netSixths += net;
            grossFifths += discounted * (!line.UnitPriceIncludesVat && line.VatRate == 20m ? 6 : 5);
            values[i] = decimal.Floor(net * 100m / 6m) / 100m;
            remainders[i] = net * 100m % 6m;
        }

        var netTotal = decimal.Round(netSixths / 6m, 2, MidpointRounding.AwayFromZero);
        var total = decimal.Round(grossFifths / 5m, 2, MidpointRounding.AwayFromZero);
        // Distribute each cent exactly once, with input order as a stable tiebreaker.
        var cents = (int)((netTotal - values.Sum()) * 100m);
        foreach (var i in Enumerable.Range(0, lines.Count).OrderByDescending(i => remainders[i]).Take(cents))
            values[i] += 0.01m;
        return new(netTotal, total, values);
    }

    public static WarehouseWithdrawal Withdraw(StoreStock stock, int quantity, decimal? newUnitPrice)
    {
        if (quantity <= 0 || quantity > stock.Quantity || stock.StockValue < 0 || newUnitPrice is < 0m)
            throw new ArgumentOutOfRangeException(nameof(quantity));

        // Reserved units participate in the average. The final withdrawal takes any residual fraction.
        var average = decimal.Round(stock.StockValue / stock.Quantity, 6, MidpointRounding.AwayFromZero);
        var carrying = quantity == stock.Quantity
            ? stock.StockValue
            : decimal.Round(stock.StockValue * quantity / stock.Quantity, 6, MidpointRounding.AwayFromZero);
        return newUnitPrice is decimal revised && revised != average
            ? new(revised, carrying, revised * quantity)
            : new(average, carrying, carrying);
    }
}
