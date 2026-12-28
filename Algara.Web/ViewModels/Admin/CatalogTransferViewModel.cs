using Algara.Data.Models;

namespace Algara.Web.ViewModels.Admin;

public sealed class CatalogTransferViewModel
{
    public bool Stock { get; set; }
    public bool WarehouseActive { get; set; }
    public bool InventoryExcel { get; set; }
    public string? PreviewId { get; set; }
    public string? Reason { get; set; }
    public bool Agreement { get; set; }
    public bool CanImport { get; set; }
    public bool CanExport { get; set; }
    public List<Category> Categories { get; set; } = [];
    public List<string> Errors { get; set; } = [];
    public List<CatalogTransferChange> Changes { get; set; } = [];
    public int Unchanged { get; set; }
}

public sealed record CatalogTransferChange(string Location, string Product, string Field, string Before, string After);
