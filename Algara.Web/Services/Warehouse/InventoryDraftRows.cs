using Algara.Data.Models;
using Algara.Web.Services.CatalogTransfer;

namespace Algara.Web.Services.Warehouse;

internal static class InventoryDraftRows
{
    // Workbook rows retain their original Excel numbers. Other positions use a separate range.
    internal const int FirstManual = 10000;

    public static List<InventoryExcelEntry>? Select(InventoryExcelSnapshot snapshot,
        IReadOnlyList<InventoryExcelEntry> current, string selection, out string message)
    {
        if (selection.StartsWith("remove:", StringComparison.Ordinal) &&
            int.TryParse(selection.AsSpan(7), out var row))
        {
            message = "Редът е премахнат от преброяването.";
            return current.Where(r => r.Row != row).ToList();
        }
        var all = selection == "moved";
        var candidates = all ? snapshot.Rows.Where(x => x.Moved) :
            snapshot.Rows.Where(x => x.InCatalogue && selection == $"{x.ProductN}:{x.VariantN ?? 0}");
        var result = current.ToList();
        var next = Math.Max(FirstManual, current.Select(x => x.Row).DefaultIfEmpty().Max() + 1);
        var present = current.Select(x => (ProductSku.Normalize(x.Code), ProductSku.Normalize(x.Sku))).ToHashSet();
        var found = false;
        foreach (var item in candidates)
        {
            found = true;
            if (present.Add((ProductSku.Normalize(item.Code), ProductSku.Normalize(item.Sku))))
                result.Add(new(next++, item.Code, item.Sku, ""));
        }
        if (!found && !all)
        {
            message = "Избраният артикул или вариант вече не е достъпен в каталога.";
            return null;
        }
        message = !all ? result.Count == current.Count ? "Артикулът вече е добавен." : "Артикулът е добавен." :
            !found ? "Няма артикули с движение в този склад." :
            result.Count == current.Count ? "Всички артикули с движение вече са добавени." :
            $"Добавени позиции с движение в склада · {result.Count - current.Count}. Въведените количества са запазени.";
        return result;
    }

    public static (List<InventoryExcelEntry> Rows, Dictionary<int, string> Costs) Merge(
        IReadOnlyList<InventoryExcelEntry> current, IReadOnlyDictionary<int, string>? costs,
        IReadOnlyList<InventoryExcelEntry> file)
    {
        static (string, string) Key(InventoryExcelEntry entry) =>
            (ProductSku.Normalize(entry.Code), ProductSku.Normalize(entry.Sku));

        var rows = file.ToList();
        var prices = new Dictionary<int, string>();
        var candidates = file.Select((row, i) => (Key: Key(row), Index: i)).GroupBy(x => x.Key)
            .Where(g => g.Count() == 1).ToDictionary(g => g.Key, g => g.Single().Index);
        var next = FirstManual;
        foreach (var existing in current)
        {
            var target = next;
            // Keep both rows on conflicting counts. The usual duplicate check then requires
            // an explicit choice. A blank from either source never erases a physical count.
            if (candidates.Remove(Key(existing), out var index) &&
                (existing.Count == "" || rows[index].Count == "" || existing.Count == rows[index].Count))
            {
                if (existing.Count != "") rows[index] = rows[index] with { Count = existing.Count };
                target = rows[index].Row;
            }
            else
            {
                rows.Add(existing with { Row = next++ });
            }
            if (existing.Count != "" && costs?.TryGetValue(existing.Row, out var cost) == true)
                prices.Add(target, cost);
        }
        return (rows, prices);
    }
}
