using Algara.Web.Services.Warehouse;

namespace Algara.Web.ViewModels.Admin;

public sealed class InventoryExcelPage
{
    public IReadOnlyList<WarehouseOption> Stores { get; init; } = [];
    public int StoreN { get; init; }
    public string StoreName => Stores.FirstOrDefault(x => x.N == StoreN)?.Name ?? "";
    public bool CanExport { get; init; }
    public bool CanImport { get; init; }
    public bool CanPrice { get; init; }
    public int PositionCount { get; set; }
    public int Parts => (PositionCount + PartSize - 1) / PartSize;
    public const int PartSize = 500;
    public string? Error { get; set; }
    public string? Info { get; set; }
    public bool ExcelOpen { get; set; }
    public string? ReturnUrl { get; set; }
    public int? ProductN { get; set; }
    public int? VariantN { get; set; }
    public Guid DraftId { get; set; }
    public string? FileName { get; set; }
    public InventoryExcelReview? Review { get; set; }
    public bool Confirming { get; set; }
    public string? Reason { get; set; }
}
