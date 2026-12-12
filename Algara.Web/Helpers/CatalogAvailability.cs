using Algara.Data.Models;

namespace Algara.Web.Helpers;

public static class CatalogAvailability
{
    // Keep availability ordering consistent with the status displayed on the product card.
    public static int Rank(Product product)
        => product.GetAvailability(product.GetDefaultVariant()) switch
        {
            ProductAvailability.InStock => 0,
            ProductAvailability.Unknown => 1,
            _ => 2
        };
}
