using Algara.Data.Models;

namespace Algara.Web.Helpers;

public static class CatalogAvailability
{
    public static bool RequiresInquiry(ProductAvailability availability)
        => availability is ProductAvailability.Inquiry or ProductAvailability.Unknown;

    // Keep availability ordering consistent with the status displayed on the product card.
    public static int Rank(Product product)
        => product.GetAvailability(product.GetDefaultVariant()) switch
        {
            ProductAvailability.InStock => 0,
            ProductAvailability.Unknown => 1,
            _ => 2
        };
}
