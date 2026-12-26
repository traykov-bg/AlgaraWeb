using Algara.Data.Models;
using Algara.Web.ViewModels.Admin;

namespace Algara.Web.Services.Warehouse;

public static class SaleRules
{
    // One credit can affect the price or the quantity. Both consume the same line's remaining value.
    public static List<CreditOption> Remaining(IEnumerable<DocumentItem> original, IEnumerable<DocumentItem> credits,
        IReadOnlyDictionary<int, decimal>? increases = null)
    {
        var used = credits.ToLookup(i => i.SourceDocumentItemN);
        return original.OrderBy(i => i.N).Select(item =>
        {
            var quantity = item.Quantity - used[item.N].Where(i => !i.ValueOnly).Sum(i => i.Quantity);
            var amount = item.SaleLineTotal + (increases?.GetValueOrDefault(item.N) ?? 0m) - used[item.N].Sum(i => i.SaleLineTotal);
            return new CreditOption(item.N, item.Name, quantity, amount, item.IsService);
        }).Where(x => x.Quantity > 0 && (x.Amount > 0 || !x.IsService)).ToList();
    }

    public static decimal Share(decimal remaining, int available, int quantity, int precision)
    {
        if (quantity <= 0 || quantity > available || remaining < 0)
            throw new ArgumentOutOfRangeException(nameof(quantity));
        return quantity == available ? remaining :
            decimal.Round(remaining * quantity / available, precision, MidpointRounding.AwayFromZero);
    }

    public static DocumentItem? CreditLine(DocumentItem source, CreditOption remaining, SaleInput input)
    {
        if (source.N != remaining.N || remaining.Quantity < 1 || remaining.Amount < 0) return null;
        var count = input.ValueOnly ? 1 : input.Quantity.GetValueOrDefault();
        decimal amount;
        if (input.ValueOnly)
        {
            if (input.CreditAmount is not decimal value || value <= 0 || value > remaining.Amount ||
                decimal.Round(value, 2) != value) return null;
            amount = value;
        }
        else
        {
            if (source.IsService || count < 1 || count > remaining.Quantity || count > 9999) return null;
            amount = Share(remaining.Amount, remaining.Quantity, count, 2);
        }
        return new DocumentItem
        {
            ProductN = source.ProductN, VariantN = source.VariantN, OrderItemN = source.OrderItemN,
            SourceDocumentItemN = source.N, Name = source.Name, Sku = source.Sku, Unit = source.Unit,
            Specification = source.Specification, IsService = source.IsService, ValueOnly = input.ValueOnly,
            Quantity = count, UnitPrice = decimal.Round(amount / count, 6, MidpointRounding.AwayFromZero),
            UnitPriceIncludesVat = true, VatRate = source.VatRate
        };
    }

    public static bool CanSell(int physical, int reserved, int own, int globallyFree, long requested) =>
        requested > 0 && own >= 0 && own <= reserved && own <= requested &&
        requested - own <= Math.Min(physical - reserved, globallyFree);

    public static decimal DepositPaid(Order order, decimal paid) =>
        Math.Min(Math.Max(0, paid), Payments.PaymentRules.Deposit(order, order.DepositExempt == true));
}
