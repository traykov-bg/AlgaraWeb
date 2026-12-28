using System.Security.Claims;
using Algara.Identity.Authorization;
using Algara.Web.ViewModels.Admin;

namespace Algara.Web.Services.Warehouse;

public sealed partial class WarehousePostingService
{
    public Task<(int DocumentN, string? Error)> PostInventoryExcelAsync(WarehouseInput form, string version,
        ClaimsPrincipal actor, CancellationToken ct, bool fromExcel = true)
    {
        if (form.Operation != "inventory" || string.IsNullOrEmpty(version))
            return Task.FromResult<(int, string?)>((0, Stale));

        return WriteAsync(form.CompanyN, actor, ct, p => PostStockAsync(p, form, ct, version, fromExcel),
            InventoryExcelPermissions(form, fromExcel));
    }

    internal static string[] InventoryExcelPermissions(WarehouseInput form, bool fromExcel = true) =>
        fromExcel ? [.. StockPermissions(form), PermissionCatalog.Products.Import] : StockPermissions(form);

    // Called after the replay check, inside the serializable posting transaction.
    // The existing inventory path still verifies reservations, eligibility, valuation
    // and every counted position's version before it allocates a document number.
    internal static bool MatchesExcelSnapshot(WarehouseInput form, string version, InventoryExcelSnapshot? current,
        bool fromExcel = true)
    {
        // Workbook limits apply to one upload. A count can also include manual
        // rows or several uploads, all posted as a single inventory document.
        if (current == null || current.CompanyN != form.CompanyN || current.StoreN != form.StoreN ||
            current.Version != version || fromExcel && !current.Active)
            return false;
        var positions = current.Rows.ToDictionary(r => (r.ProductN, r.VariantN));
        foreach (var line in form.Lines)
        {
            if (!positions.TryGetValue((line.ProductN, line.VariantN), out var item) ||
                item.StockVersion != line.Version) return false;
            if (line.UnitPrice.HasValue && line.Quantity <= item.Quantity) return false;
            if (!line.UnitPrice.HasValue && item.Quantity == 0 && line.Quantity > 0) return false;
        }
        return true;
    }
}
