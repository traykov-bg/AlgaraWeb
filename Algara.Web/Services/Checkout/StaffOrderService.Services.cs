using Algara.Data.Models;
using Microsoft.EntityFrameworkCore;
namespace Algara.Web.Services.Checkout;

public sealed partial class StaffOrderService
{
    private async Task<List<OrderItem>> BuildServiceRowsAsync(IReadOnlyList<AgreedService> services, bool acceptedOffer, CancellationToken ct)
    {
        if (!AgreedOffer.ValidServices(services)) throw new ServiceProductConfigurationException("Услуги");
        var registry = await OrderServiceLines.LoadRegistryAsync(db, ct);
        var rows = new List<OrderItem>();
        foreach (var service in services)
        {
            // Accepted offers keep the product and role agreed in that immutable version.
            // The nullable product is used only for offers recorded before service products existed.
            if (acceptedOffer && service.ProductN.HasValue)
            {
                var product = await db.Products.AsNoTracking().SingleOrDefaultAsync(p => p.N == service.ProductN && p.IsService, ct);
                if (product == null) throw new ServiceProductConfigurationException(service.ServiceRole);
                rows.Add(OrderServiceLines.Create(product, service.ServiceRole, service.Name, service.Amount));
            }
            else rows.Add(OrderServiceLines.Create(registry, service.ServiceRole, service.Name, service.Amount));
        }
        return rows;
    }
}
