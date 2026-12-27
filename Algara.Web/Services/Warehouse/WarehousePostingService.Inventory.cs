using Algara.Data.Models;
using Algara.Identity.Authorization;
using Algara.Web.ViewModels.Admin;
using Microsoft.EntityFrameworkCore;

namespace Algara.Web.Services.Warehouse;

public sealed partial class WarehousePostingService
{
    public const string InventoryMatches = "Всички преброени количества съвпадат с отчетените. Не е издаден документ.";

    private sealed record InventoryPosition(StoreStock Stock, string? HistoricalName, long Allocated);
    private sealed record InventoryLine(StoreStock Stock, DocumentItem Item, decimal? Withdrawal);

    public static string? ValidateInventoryRows(IReadOnlyList<WarehouseLineInput> lines)
    {
        if (lines.Count == 0) return "Добавете поне един артикул за преброяване.";
        var keys = new HashSet<(int ProductN, int? VariantN)>();
        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            if (line.ProductN <= 0 || line.VariantN is <= 0 || line.OrderItemN.HasValue ||
                line.Discount != 0 || line.UnitPriceIncludesVat == true)
                return $"Ред {i + 1} съдържа невалидни данни за инвентаризация.";
            if (!keys.Add((line.ProductN, line.VariantN)))
                return $"Ред {i + 1} повтаря артикул и вариант. Въведете общия брой на един ред.";
            if (line.Quantity is < 0 or > 1_000_000)
                return $"На ред {i + 1} въведете от 0 до 1 000 000 преброени бройки.";
            if (line.UnitPrice.HasValue && !ValidUnitPrice(line.UnitPrice.Value, false))
                return $"Проверете единичната стойност без ДДС на ред {i + 1}.";
        }
        return null;
    }

    // An empty version is valid only for a new position, never for a previously counted one.
    public static string? ValidateInventoryPosition(int storeN, WarehouseLineInput line, StoreStock? stock, long allocated, bool canPrice = true)
    {
        if (stock == null)
        {
            if (!string.IsNullOrEmpty(line.Version) || allocated != 0) return Stale;
        }
        else
        {
            if (stock.StoreN != storeN || stock.ProductN != line.ProductN || stock.VariantN != line.VariantN ||
                stock.ReservedQuantity != allocated || string.IsNullOrEmpty(line.Version) ||
                Convert.ToBase64String(stock.RowVersion) != line.Version) return Stale;
            if (line.Quantity < stock.ReservedQuantity)
                return $"Преброеното количество е под запазените {stock.ReservedQuantity} бр. Проверете резервациите.";
        }
        if (line.Quantity > 0 && (stock == null || stock.Quantity == 0) && !line.UnitPrice.HasValue)
            return canPrice ? "Въведете единична себестойност за новата наличност."
                : "Нова наличност може да се заведе от служител с право за складова себестойност.";
        return null;
    }

    private async Task<Document> PostInventoryAsync(Posting p, WarehouseInput form, Partner store, string request, CancellationToken ct)
    {
        if (ValidateInventoryRows(form.Lines) is string failure) throw new Rejected(failure);

        // Query bounded batches of IDs, but validate and post the entire count in one transaction.
        var positions = new Dictionary<(int, int?), InventoryPosition>();
        var products = new Dictionary<int, Product>();
        foreach (var ids in form.Lines.Select(x => x.ProductN).Distinct().Chunk(500))
        {
            foreach (var pair in await ProductsAsync(ids.ToList(), ct))
                products.Add(pair.Key, pair.Value);

            var rows = await db.StoreStocks.Where(s => s.StoreN == store.N && ids.Contains(s.ProductN))
                .Select(s => new
                {
                    Stock = s,
                    HistoricalName = s.Product.IsService ? null : db.DocumentItems
                        .Where(i => i.StockValue != null && i.Document.StoreN == s.StoreN &&
                            i.ProductN == s.ProductN && i.VariantN == s.VariantN)
                        .OrderByDescending(i => i.N).Select(i => i.Name).FirstOrDefault(),
                    Allocated = db.StoreReservations.Where(r => r.StoreStockN == s.N).Sum(r => (long)r.Quantity)
                }).ToListAsync(ct);
            foreach (var row in rows)
                positions.Add((row.Stock.ProductN, row.Stock.VariantN), new(row.Stock, row.HistoricalName, row.Allocated));
        }

        var changes = new List<InventoryLine>();
        var canPrice = await p.Access.HasPermissionAsync(p.Actor, PermissionCatalog.Prices.Cost, ct);
        for (var i = 0; i < form.Lines.Count; i++)
        {
            var line = form.Lines[i];
            var position = positions.GetValueOrDefault((line.ProductN, line.VariantN));
            var stock = position?.Stock;
            if (ValidateInventoryPosition(store.N, line, stock, position?.Allocated ?? 0L, canPrice) is string error)
                throw new Rejected($"Ред {i + 1}. {error}");

            var name = products.TryGetValue(line.ProductN, out var product) ? ItemName(product, line.VariantN) : null;
            // An archived article is countable only in a warehouse where that exact item has moved.
            name ??= position?.HistoricalName;
            if (string.IsNullOrWhiteSpace(name))
                throw new Rejected($"Ред {i + 1}. Артикулът или вариантът е неактивен и няма движение в този склад.");

            var difference = line.Quantity - (stock?.Quantity ?? 0);
            if (difference == 0) continue;
            stock ??= new StoreStock { StoreN = store.N, ProductN = line.ProductN, VariantN = line.VariantN };
            var withdrawal = difference < 0 ? WarehouseValuation.Withdraw(stock, -difference, null) : null;
            var price = withdrawal?.UnitPrice ?? line.UnitPrice ??
                decimal.Round(stock.StockValue / stock.Quantity, 6, MidpointRounding.AwayFromZero);
            var item = new DocumentItem
            {
                ProductN = line.ProductN, VariantN = line.VariantN, Quantity = difference,
                UnitPrice = price, Name = name, Unit = "бр."
            };
            changes.Add(new(stock, item, withdrawal?.CarryingValue));
        }

        // All rows, including unchanged ones, have passed the version and reservation checks.
        if (changes.Count == 0) throw new Rejected(InventoryMatches);
        var document = Header(p, form, DocumentType.Inventory, DocumentDirection.Outgoing, store, null, form.SubmissionId);
        document.Items = changes.Select(x => x.Item).ToList();
        await AssignNumbersAsync(document, null, null, ct);
        Record(p, document, "Posted", new PostedDetails(request, document.Number, false));
        db.Documents.Add(document);

        // Shortages consume exact carrying values. Allocate incoming cents only among surpluses,
        // so adding a shortage to the same count cannot change another product's cost.
        var surplus = WarehouseValuation.Calculate(document.Items.Where(i => i.Quantity > 0).ToArray());
        var index = 0;
        foreach (var row in changes)
        {
            if (row.Stock.N == 0) db.StoreStocks.Add(row.Stock);
            Move(document.StoreN, row.Stock, row.Item, row.Withdrawal is decimal cost ? -cost : surplus.NetByLine[index++]);
        }
        return document;
    }
}
