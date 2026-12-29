namespace Algara.Data.Models;

public enum ProductOrderMode
{
    StockOnly = 0,
    AllowManufacture = 1,
    InquiryOnly = 2
}

public enum ProductAvailability
{
    Unknown,
    InStock,
    MadeToOrder,
    Inquiry,
    OutOfStock
}

public static class DeliveryPolicy
{
    public const int DeliveryWorkingDays = 5;
    public const int ManufacturingWorkingDays = 30;
    public const int MaxStockQuantity = 1_000_000;

    public static ProductAvailability GetAvailability(int? stockQuantity, ProductOrderMode mode, int requested = 1)
    {
        if (stockQuantity < 0) throw new ArgumentOutOfRangeException(nameof(stockQuantity));
        if (requested < 1) throw new ArgumentOutOfRangeException(nameof(requested));
        if (mode == ProductOrderMode.InquiryOnly) return ProductAvailability.Inquiry;
        if (!stockQuantity.HasValue || !Enum.IsDefined(mode)) return ProductAvailability.Unknown;
        if (stockQuantity < requested && mode == ProductOrderMode.AllowManufacture)
            return ProductAvailability.MadeToOrder;
        return stockQuantity == 0 ? ProductAvailability.OutOfStock : ProductAvailability.InStock;
    }
}
