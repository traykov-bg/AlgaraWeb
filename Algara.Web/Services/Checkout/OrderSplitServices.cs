using Algara.Data.Models;

namespace Algara.Web.Services.Checkout;

public sealed record SplitServiceAllocation(OrderItem Source, decimal Remaining, decimal Separated, bool MoveZero);

public static class OrderSplitServices
{
    public static IReadOnlyList<SplitServiceAllocation>? Allocate(IReadOnlyList<OrderItem> services,
        IReadOnlyDictionary<int, decimal> amounts, IReadOnlyCollection<int> zeroServiceItems)
    {
        if (services.Any(i => !i.IsService || i.ServiceRole == ServiceProductRoles.Delivery || i.Quantity != 1 || i.UnitPrice < 0) ||
            amounts.Keys.Any(n => services.All(i => i.N != n)) ||
            zeroServiceItems.Distinct().Count() != zeroServiceItems.Count ||
            zeroServiceItems.Any(n => services.All(i => i.N != n || i.UnitPrice != 0))) return null;
        var result = new List<SplitServiceAllocation>();
        foreach (var service in services)
        {
            var amount = amounts.GetValueOrDefault(service.N);
            if (amount < 0 || amount > service.UnitPrice || decimal.Round(amount, 2) != amount) return null;
            result.Add(new(service, service.UnitPrice - amount, amount, zeroServiceItems.Contains(service.N)));
        }
        return result;
    }

    public static OrderItem Copy(OrderItem source, decimal amount) => new()
    {
        ProductN = source.ProductN, ProductName = source.ProductName, Sku = source.Sku,
        IsService = true, ServiceRole = source.ServiceRole, Quantity = 1, UnitPrice = amount,
        CatalogUnitPrice = source.CatalogUnitPrice, ExecutionComment = source.ExecutionComment
    };
}
