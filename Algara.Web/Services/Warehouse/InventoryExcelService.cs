using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Algara.Data.Data;
using Algara.Data.Models;
using Algara.Web.Services.CatalogTransfer;
using Algara.Web.ViewModels.Admin;
using Microsoft.EntityFrameworkCore;

namespace Algara.Web.Services.Warehouse;

public sealed record InventoryExcelPosition(string Code, string Sku, string Name, int Quantity, int Reserved,
    int ProductN, int? VariantN, string? StockVersion, [property: JsonIgnore] string? ImageUrl = null,
    bool Moved = false, bool InCatalogue = true);

public sealed record InventoryExcelSnapshot(int CompanyN, int StoreN, string StoreName, string Version,
    IReadOnlyList<InventoryExcelPosition> Rows, bool Active = true);

public sealed record InventoryExcelLine(int Row, string Code, string Sku, string Name, int Quantity, int Reserved,
    string Count, string Cost, string? Error, bool NeedsCost, int? Counted, int? Difference,
    string? CodeError, bool Duplicate, string? ImageUrl);

public sealed record InventoryExcelReview(IReadOnlyList<InventoryExcelLine> Lines, List<WarehouseLineInput> Inputs)
{
    public bool CanPost => Inputs.Count != 0;
}

public sealed class InventoryExcelService(ShopDbContext db)
{
    public async Task<InventoryExcelSnapshot?> SnapshotAsync(int storeN, CancellationToken ct, bool withImages = false,
        bool allowManual = false)
    {
        // Manual inventory is available while setting up a warehouse. Importing
        // quantities from Excel requires the current company's warehouse activation.
        var store = await db.Stores.Where(s => s.N == storeN && s.Partner.IsActive &&
                s.Partner.CompanyPartnerN != s.N && db.OwnCompanyRegisters.Any(r =>
                    r.N == OwnCompanyRegister.SingletonN && r.CompanyN == s.Partner.CompanyPartnerN &&
                    r.Company!.IsActive && r.Company.CompanyPartnerN == r.CompanyN))
            .Select(s => new
            {
                CompanyN = s.Partner.CompanyPartnerN, s.Partner.SiteName,
                Active = db.WarehouseActivations.Any(a => a.CompanyN == s.Partner.CompanyPartnerN)
            }).SingleOrDefaultAsync(ct);
        if (store?.CompanyN is not int companyN || !store.Active && !allowManual) return null;

        // Start with countable catalogue items, including those never stocked here.
        // Neither the old catalogue stock fields nor balances of other stores apply.
        var products = await db.Products.Where(p => p.IsActive && !p.IsService && p.OptionKind == ProductOptionKind.None)
            .Select(p => new InventoryExcelPosition(p.Sku, p.Sku, p.Name, 0, 0, p.N, null, null,
                withImages ? p.Images.OrderBy(i => i.DisplayOrder).ThenBy(i => i.N).Select(i => i.ImageUrl)
                    .FirstOrDefault() ?? p.ImageUrl : null, false, true)).ToListAsync(ct);
        var positions = products.ToDictionary(p => (p.ProductN, p.VariantN));
        var variants = await db.ProductVariants.Where(v => v.Product.IsActive && !v.Product.IsService &&
                v.IsActive && v.Color.IsActive &&
                (v.Product.OptionKind == ProductOptionKind.Color && v.Color.FabricN == null ||
                 v.Product.OptionKind == ProductOptionKind.Fabric && v.Color.Fabric != null && v.Color.Fabric.IsActive &&
                 v.Product.FabricSurcharges.Any(s => s.FabricN == v.Color.FabricN)))
            .Select(v => new
            {
                v.ProductN, v.N, Code = v.Product.Sku, v.Sku, v.Product.Name,
                Fabric = v.Color.Fabric!.Name, Color = v.Color.Name,
                ImageUrl = withImages ? (v.Image!.ProductN == v.ProductN ? v.Image.ImageUrl : null) ??
                    v.Product.Images.OrderBy(i => i.DisplayOrder).ThenBy(i => i.N)
                        .Select(i => i.ImageUrl).FirstOrDefault() ?? v.Product.ImageUrl : null
            }).ToListAsync(ct);
        foreach (var v in variants)
            positions.Add((v.ProductN, v.N), new(v.Code, v.Sku, ItemName(v.Name, v.Fabric, v.Color),
                0, 0, v.ProductN, v.N, null, v.ImageUrl));

        // Match manual inventory: archived articles can be counted only where the
        // exact product/variant has moved. Keep sold-out positions and their versions.
        var balances = await db.StoreStocks.Where(s => s.StoreN == storeN && !s.Product.IsService)
            .Select(s => new
            {
                s.ProductN, s.VariantN, s.Quantity, s.ReservedQuantity, s.RowVersion,
                s.Product.Name, s.Product.Sku, VariantSku = s.Variant!.Sku, Color = s.Variant!.Color.Name,
                Fabric = s.Variant!.Color.Fabric!.Name,
                ImageUrl = withImages ? (s.Variant!.Image!.ProductN == s.ProductN ? s.Variant.Image.ImageUrl : null) ??
                    s.Product.Images.OrderBy(i => i.DisplayOrder).ThenBy(i => i.N)
                        .Select(i => i.ImageUrl).FirstOrDefault() ?? s.Product.ImageUrl : null,
                Moved = db.DocumentItems.Any(i => i.Document.StoreN == s.StoreN && i.StockValue != null &&
                    i.ProductN == s.ProductN && i.VariantN == s.VariantN)
            }).ToListAsync(ct);
        foreach (var b in balances)
        {
            var key = (b.ProductN, b.VariantN);
            positions[key] = new(b.Sku, b.VariantSku ?? b.Sku, ItemName(b.Name, b.Fabric, b.Color),
                b.Quantity, b.ReservedQuantity, b.ProductN, b.VariantN, Convert.ToBase64String(b.RowVersion),
                b.ImageUrl, b.Moved, positions.ContainsKey(key));
        }
        return Snapshot(companyN, storeN, store.SiteName, positions.Values, store.Active);
    }

    private static string ItemName(string name, string? fabric, string? color) =>
        string.Join(" · ", new[] { name, fabric, color }.Where(x => !string.IsNullOrWhiteSpace(x)));

    internal static InventoryExcelSnapshot Snapshot(int companyN, int storeN, string storeName,
        IEnumerable<InventoryExcelPosition> positions, bool active = true)
    {
        var rows = positions.Where(x => x.InCatalogue || x.Moved)
            .OrderBy(x => x.Code, StringComparer.Ordinal).ThenBy(x => x.Sku, StringComparer.Ordinal)
            .ThenBy(x => x.ProductN).ThenBy(x => x.VariantN).ToArray();
        var version = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(
            new { companyN, storeN, storeName, active, rows })));
        return new(companyN, storeN, storeName, version, rows, active);
    }

    public static InventoryExcelReview Review(InventoryExcelSnapshot snapshot, IReadOnlyList<InventoryExcelEntry> rows,
        IReadOnlyDictionary<int, string> costs, bool canPrice, bool fromExcel = true)
    {
        var catalogue = snapshot.Rows.GroupBy(x => ProductSku.Normalize(x.Sku))
            .ToDictionary(g => g.Key, g => g.Count() == 1 ? g.First() : null);
        var duplicates = rows.GroupBy(r => ProductSku.Normalize(r.Sku)).Where(g => g.Count() > 1)
            .Select(g => g.Key).ToHashSet();
        var repeatedRows = rows.GroupBy(r => r.Row).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet();
        var lines = new List<InventoryExcelLine>(rows.Count);
        var inputs = new List<WarehouseLineInput>(rows.Count);
        foreach (var row in rows)
        {
            var code = ProductSku.Normalize(row.Code);
            var sku = ProductSku.Normalize(row.Sku);
            var item = catalogue.GetValueOrDefault(sku);
            var count = row.Count.Trim();
            var cost = "";
            string? error = null;
            int? counted = null;
            decimal? unitPrice = null;
            var needsCost = false;
            if (fromExcel && !snapshot.Active)
                error = "За импорт от Excel първо активирайте склада.";
            else if (row.Row <= 0 || repeatedRows.Contains(row.Row))
                error = "Невалиден или повторен номер на ред.";
            else if (!ProductSku.IsValid(sku) || item == null)
                error = "Непознат или нееднозначен артикулен код. Проверете кода или изключете реда.";
            else if (ProductSku.Normalize(item.Code) != code)
                error = "Артикулният код не съответства на кода на продукта.";
            var codeError = error;
            if (error == null && duplicates.Contains(sku))
            {
                // A manual count can conflict with a later workbook row. Keep its explicit
                // price while the operator decides which of the two counts to retain.
                if (canPrice) cost = costs.GetValueOrDefault(row.Row)?.Trim() ?? "";
                error = "Кодът се повтаря. Оставете един ред с общото количество.";
            }
            else if (error == null && count.Length != 0 && item != null)
            {
                if (!count.All(char.IsAsciiDigit) || !int.TryParse(count, NumberStyles.None, CultureInfo.InvariantCulture,
                        out var number) || number > DeliveryPolicy.MaxStockQuantity)
                    error = "Въведете цяло число от 0 до 1 000 000.";
                else
                {
                    counted = number;
                    if (number < item.Reserved)
                        error = $"Запазени са {item.Reserved} бр. Проверете броя или резервациите.";
                    else if (number > item.Quantity)
                    {
                        // A surplus over existing stock defaults to the current
                        // average. Only a position without stock needs a new cost.
                        needsCost = item.Quantity == 0;
                        var entered = costs.GetValueOrDefault(row.Row)?.Trim() ?? "";
                        if (!canPrice && (needsCost || entered.Length > 0))
                            error = needsCost
                                ? "Нова наличност може да се заведе от служител с право за складова себестойност."
                                : "Нямате право да въвеждате складова себестойност.";
                        else if (needsCost || entered.Length > 0)
                        {
                            cost = entered;
                            unitPrice = Cost(cost);
                            if (unitPrice == null) error = "Въведете себестойност от 0,01 до 999 999,99 € без ДДС.";
                        }
                    }
                    if (error == null)
                        inputs.Add(new WarehouseLineInput
                        {
                            ProductN = item.ProductN, VariantN = item.VariantN, Quantity = number,
                            Version = item.StockVersion, UnitPrice = unitPrice
                        });
                }
            }
            lines.Add(new(row.Row, code, sku, item?.Name ?? "", item?.Quantity ?? 0, item?.Reserved ?? 0,
                count, cost, error, needsCost, counted, error == null ? counted - item?.Quantity : null,
                codeError, duplicates.Contains(sku), item?.ImageUrl));
        }
        // Blank skips the position. Matching counts still participate in the locked recheck.
        if (lines.Any(l => l.Error != null) || !lines.Any(l => l.Difference is < 0 or > 0)) inputs.Clear();
        return new(lines, inputs);
    }

    private static decimal? Cost(string text)
    {
        var parts = text.Split('.', ',');
        if (parts.Length > 2 || parts.Any(p => p.Length is < 1 or > 6 || !p.All(char.IsAsciiDigit))) return null;
        return decimal.TryParse(text.Replace(',', '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture,
            out var amount) && WarehousePostingService.ValidUnitPrice(amount, false) ? amount : null;
    }
}
