using Algara.Data.Data;
using Algara.Data.Models;
using Microsoft.EntityFrameworkCore;

namespace Algara.Web.Services.Checkout;

public sealed class ServiceProductConfigurationException(string role)
    : InvalidOperationException("Не е настроен активен служебен артикул за услугата: " + role + ". Проверете „Служебни артикули за услуги“.");

public static class OrderServiceLines
{
    public static async Task<IReadOnlyDictionary<string, Product>> LoadRegistryAsync(ShopDbContext db, CancellationToken ct = default)
    {
        var registers = await db.ServiceProductRegisters.AsNoTracking().Include(r => r.Product)
            .Where(r => r.Product != null && r.Product.IsService && r.Product.IsActive).ToListAsync(ct);
        return registers.ToDictionary(r => r.Register, r => r.Product!, StringComparer.Ordinal);
    }

    public static OrderItem Create(IReadOnlyDictionary<string, Product> registry, string role, string? name, decimal amount)
        => registry.TryGetValue(role, out var product) ? Create(product, role, name, amount) : throw new ServiceProductConfigurationException(role);

    public static OrderItem Create(Product product, string role, string? name, decimal amount)
    {
        if (!product.IsService || !ServiceProductRoles.All.Contains(role)) throw new ArgumentException("Invalid service product or role.");
        if (!AgreedOffer.Money(amount, true)) throw new ArgumentOutOfRangeException(nameof(amount));
        name = string.IsNullOrWhiteSpace(name) ? product.Name : name.Trim();
        if (name.Length > 300 || name.Any(char.IsControl)) throw new ArgumentException("Invalid service name.", nameof(name));
        return new OrderItem
        {
            ProductN = product.N, IsService = true, ServiceRole = role, Quantity = 1,
            ProductName = name, Sku = product.Sku, UnitPrice = amount, CatalogUnitPrice = product.Price
        };
    }

    public static bool IsDelivery(OrderItem item) => item.IsService && item.ServiceRole == ServiceProductRoles.Delivery;
    public static IEnumerable<OrderItem> Services(Order order) => order.OrderItems.Where(i => i.IsService && !IsDelivery(i)).OrderBy(i => i.N);
}
