using Algara.Data.Models;

namespace Algara.Web.ViewModels.Admin;

public sealed class WarehouseReconciliation
{
    public int? CompanyN { get; set; }
    public string? CompanyName { get; set; }
    public string CompanyVersion { get; set; } = "";
    public string? Q { get; set; }
    public string? State { get; set; }
    public int? OrderN { get; set; }
    public int? ProductN { get; set; }
    public int? VariantN { get; set; }
    public int Page { get; set; }
    public int Size { get; set; }
    public int Count { get; set; }
    public int PageCount => Math.Max(1, (int)Math.Ceiling(Count / (double)Size));
    public bool ShowLines => OrderN.HasValue || ProductN.HasValue;
    public long Physical { get; set; }
    public long Reserved { get; set; }
    public long Open { get; set; }
    public long Deducted { get; set; }
    public List<ReconciliationPosition> Positions { get; set; } = [];
    public List<ReconciliationOrderLine> Lines { get; set; } = [];
    public List<ReconciliationStock> Stocks { get; set; } = [];
}

public sealed record ReconciliationPosition(int ProductN, int? VariantN, string Sku, string Name, string? Variant,
    int? Catalog, long LegacyHeld, long Deducted, long Ready, long Open, long? Physical, long Reserved)
{
    public long? CatalogFree => Catalog.HasValue ? Math.Max(0, Catalog.Value - LegacyHeld) : null;
    public long? WarehouseFree => Physical - Reserved;
    public long ExpectedHeld => LegacyHeld + Deducted + Ready;
    public bool Matches => Physical.HasValue && CatalogFree.HasValue && CatalogFree == WarehouseFree && ExpectedHeld == Reserved;
}

public sealed record ReconciliationStock(int N, int ProductN, int? VariantN, string Store, int Quantity, int Reserved, byte[] Version)
{
    public int Free => Quantity - Reserved;
}

public sealed record ReconciliationOrderLine(int N, int OrderN, byte[] OrderVersion, OrderStatus Status, int ProductN,
    int? VariantN, string? Name, string? Variant, string? Sku, int Quantity, int Reserved, int Deducted, int Ready, bool Individual)
{
    public Dictionary<int, int> Allocations { get; } = [];
    public long Allocated => Allocations.Values.Sum(n => (long)n);
    public long OtherCompanyAllocated { get; set; }
    public long Remaining => Math.Max(0, Quantity - Allocated - OtherCompanyAllocated);
}

public sealed class WarehouseReservationForm
{
    public int CompanyN { get; set; }
    public string? CompanyVersion { get; set; }
    public int StoreStockN { get; set; }
    public string? StockVersion { get; set; }
    public int OrderItemN { get; set; }
    public string? OrderVersion { get; set; }
    public int Quantity { get; set; }
}
