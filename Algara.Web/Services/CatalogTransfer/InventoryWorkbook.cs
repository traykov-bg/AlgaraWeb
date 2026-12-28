using Algara.Data.Models;

namespace Algara.Web.Services.CatalogTransfer;

public sealed record InventoryExcelRow(string Code, string Sku, string Name);
public sealed record InventoryExcelEntry(int Row, string Code, string Sku, string Count);
public sealed record InventoryExcelFile(string? Ticket, IReadOnlyList<InventoryExcelEntry> Rows);

/// <summary>Blank count sheets are independent of the store selected in the application.</summary>
public static class InventoryWorkbook
{
    private const string SheetName = "Наличности";
    private const string Title = "АЛГАРА     /     Инвентаризация";
    private const string Instructions = "Попълнете „Преброено“. Празна клетка пропуска реда. Въведете 0 при липса.";
    private const int TitleRows = 2;
    public const int MaxRows = CatalogXlsx.MaxRowsPerSheet - TitleRows;
    private static readonly string[] Headers = ["Код на продукта", "Артикулен код", "Наименование", "Преброено"];

    // Older exports carried a protected store ticket and two informational columns.
    // The controller verifies the ticket. The old balances are never inputs.
    private static readonly string[] LegacyHeaders =
        ["Код на продукта", "Артикулен код", "Наименование", "По система", "Резервирани", "Преброено"];
    private static readonly string[] MetadataHeaders = ["Формат", "Склад", "Версия на експорта"];
    private const string LegacyInstructions =
        "Попълнете „Преброено“ с всички бройки, включително резервираните. Празно пропуска реда. Въведете 0 при липса.";

    public static byte[] Write(IReadOnlyList<InventoryExcelRow> rows)
    {
        if (rows.Count == 0) throw new InvalidDataException("Няма артикули за експорт.");
        CheckSize(rows.Count, rows.Select(row => row.Code));
        var data = rows.Select(row => new[] { row.Code, row.Sku, row.Name, "" }).ToArray();
        return CatalogXlsx.Write([
            new CatalogSheet(SheetName, Headers, data)
            {
                TitleRows = [Title, Instructions],
                ColumnWidths = new Dictionary<int, int> { [0] = 23, [1] = 23, [2] = 49, [3] = 19 },
                CountColumn = (3, DeliveryPolicy.MaxStockQuantity)
            }
        ]);
    }

    public static InventoryExcelFile Read(Stream input)
    {
        var sheets = CatalogXlsx.Read(input, SheetName, TitleRows);
        var data = sheets.First(s => !s.Hidden);
        string? ticket = null;
        if (sheets.Count == 1)
        {
            if (!data.Headers.SequenceEqual(Headers) ||
                data.TitleRows.Count != 0 && !data.TitleRows.SequenceEqual([Title, Instructions]))
                throw new InvalidDataException("Използвайте шаблона за инвентаризация и запазете имената и реда на колоните.");
        }
        else
        {
            var metadata = sheets.SingleOrDefault(s => s.Name == "Служебни данни");
            if (sheets.Count != 2 || data.Name != SheetName || !data.Headers.SequenceEqual(LegacyHeaders) ||
                metadata is not { Hidden: true } || !metadata.Headers.SequenceEqual(MetadataHeaders) || metadata.Rows.Count != 1)
                throw new InvalidDataException("Използвайте един лист с четирите колони от шаблона за инвентаризация.");
            var info = metadata.Rows[0];
            if (info[0] != "Algara.Inventory.1" || string.IsNullOrWhiteSpace(info[1]) || string.IsNullOrWhiteSpace(info[2]) ||
                !data.TitleRows.SequenceEqual([$"{Title}     ·     {info[1]}", LegacyInstructions]))
                throw new InvalidDataException("Старият шаблон е променен. Изтеглете нов файл за инвентаризация.");
            ticket = info[2];
        }

        // The last column is D on new sheets and F on legacy exports. A blank
        // count is distinct from a zero. Keep the actual worksheet row numbers.
        var entries = new List<InventoryExcelEntry>();
        for (var i = 0; i < data.Rows.Count; i++)
        {
            var row = data.Rows[i];
            if (row.All(string.IsNullOrWhiteSpace)) continue;
            entries.Add(new(i + data.TitleRows.Count + 2, ProductSku.Normalize(row[0]), ProductSku.Normalize(row[1]),
                row[^1].Trim()));
        }
        if (entries.Count == 0) throw new InvalidDataException("В листа няма артикули.");
        CheckSize(entries.Count, entries.Select(row => row.Code));
        return new(ticket, entries);
    }

    private static void CheckSize(int count, IEnumerable<string> codes)
    {
        if (count > MaxRows || codes.Distinct(StringComparer.OrdinalIgnoreCase).Count() > CatalogWorkbook.MaxProducts)
            throw new InvalidDataException($"Един файл поддържа до {CatalogWorkbook.MaxProducts} продукта и {MaxRows} реда. Стеснете филтрите.");
    }
}
