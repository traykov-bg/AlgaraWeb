using System.Globalization;
using System.Text.RegularExpressions;
using Algara.Data.Models;
using Algara.Web.ViewModels.Admin;

namespace Algara.Web.Services.CatalogTransfer;

public sealed record CatalogImportRow(AdminProductFormViewModel Form, string Location)
{
    public Dictionary<string, string> FieldLocations { get; } = new(StringComparer.Ordinal);
    public string ErrorLocation(string field) => FieldLocations.GetValueOrDefault(field) ?? (Location + (field.Length == 0 ? "" : ", " + field));
}

public sealed record CatalogLookups(IReadOnlyList<Category> Categories, IReadOnlyList<SubCategory> Subcategories,
    IReadOnlyList<CatalogColor> Colors, IReadOnlyList<Fabric> Fabrics);

/// <summary>Readable workbook contract; technical identities stay in a hidden worksheet.</summary>
public static class CatalogWorkbook
{
    public const int MaxProducts = 500;
    private const string MetadataName = "Служебни данни";
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
    private static readonly string[] ProductHeaders = ["Артикулен код", "Наименование", "Описание", "Материали", "Наименование на английски", "Описание на английски", "Материали на английски", "Ширина (см)", "Височина (см)", "Дълбочина (см)", "Цена (€)", "Категория", "Подкатегории", "Вид варианти", "Услуга", "По поръчка", "Препоръчан", "Само за служители", "Активен"];
    private static readonly string[] ProductFields = ["Sku", "Name", "Description", "Materials", "EnglishName", "EnglishDescription", "EnglishMaterials", "WidthCm", "HeightCm", "DepthCm", "Price", "CategoryN", "SelectedSubCategoryNs", "OptionKind", "IsService", "IsCustomizable", "IsFeatured", "IsStaffOnly", "IsActive"];
    private static readonly string[] VariantHeaders = ["Код на продукта", "Артикулен код", "Дамаска", "Цвят", "Доплащане (€)", "Основен", "Активен"];
    private static readonly string[] FabricHeaders = ["Код на продукта", "Дамаска", "Доплащане (€)"];
    private static readonly string[] StockHeaders = ["Код на продукта", "Артикулен код", "Наименование", "Количество"];
    private static readonly string[] MetadataHeaders = ["Версия", "Операция", "Код на продукта", "Артикулен код", "ID на продукт", "ID на вариант", "Версия на продукта"];

    public static AdminProductFormViewModel FromProduct(Product p)
    {
        var en = p.Translations.SingleOrDefault(t => t.Language == "en");
        return new()
        {
            N = p.N, RowVersion = Convert.ToBase64String(p.RowVersion), Sku = p.Sku, Name = p.Name,
            Description = p.Description, Materials = p.Materials, EnglishName = en?.Name,
            EnglishDescription = en?.Description, EnglishMaterials = en?.Materials,
            WidthCm = p.WidthCm, HeightCm = p.HeightCm, DepthCm = p.DepthCm, Price = p.Price,
            CategoryN = p.CategoryN, SelectedSubCategoryNs = p.ProductSubCategories.Select(s => s.SubCategoryN).Order().ToList(),
            // These settings are not workbook columns. Keep the saved values on import.
            OrderMode = p.OrderMode, ManufacturingDays = p.ManufacturingDays,
            OptionKind = p.OptionKind, StockQuantity = p.StockQuantity, IsService = p.IsService,
            IsCustomizable = p.IsCustomizable, IsFeatured = p.IsFeatured, IsStaffOnly = p.IsStaffOnly, IsActive = p.IsActive,
            AllowsCourier = p.AllowsCourier, UseCatalogDimensionsForShipping = p.UseCatalogDimensionsForShipping,
            Images = p.Images.OrderBy(i => i.DisplayOrder).ThenBy(i => i.N).Select(i => new AdminProductImageViewModel
            { N = i.N, ImageUrl = i.ImageUrl, DisplayOrder = i.DisplayOrder }).ToList(),
            ShippingParcels = p.ShippingParcels.OrderBy(x => x.Position).Select(x => new AdminProductShippingParcelViewModel
            { WeightKg = x.WeightKg, WidthCm = x.WidthCm, HeightCm = x.HeightCm, DepthCm = x.DepthCm }).ToList(),
            Variants = p.Variants.OrderBy(v => v.N).Select(v => new AdminProductVariantViewModel
            { N = v.N, CatalogColorN = v.CatalogColorN, Sku = v.Sku, StockQuantity = v.StockQuantity,
                Surcharge = v.Surcharge, ProductImageN = v.ProductImageN, IsDefault = v.IsDefault, IsActive = v.IsActive }).ToList(),
            FabricSurcharges = p.FabricSurcharges.OrderBy(f => f.FabricN).Select(f => new AdminProductFabricSurchargeViewModel
            { FabricN = f.FabricN, Surcharge = f.Surcharge }).ToList()
        };
    }



    public static IReadOnlyList<CatalogSheet> Export(IReadOnlyList<Product> products, bool stock, CatalogLookups? lookups = null)
    {
        if (products.Count > MaxProducts) throw new InvalidDataException($"Един файл поддържа до {MaxProducts} продукта. Ограничете избора с филтри.");
        lookups ??= DeriveLookups(products);
        var selected = products.Where(p => !stock || !p.IsService).ToList();
        var result = new List<CatalogSheet>();
        if (stock)
        {
            var rows = new List<IReadOnlyList<string>>();
            foreach (var p in selected)
            {
                if (p.OptionKind == ProductOptionKind.None) rows.Add([p.Sku, p.Sku, p.Name, S(p.StockQuantity)]);
                foreach (var v in p.Variants.OrderBy(v => v.N)) rows.Add([p.Sku, v.Sku, p.Name, S(v.StockQuantity)]);
            }
            result.Add(new("Наличности", StockHeaders, rows));
        }
        else
        {
            result.Add(new("Продукти", ProductHeaders, selected.Select(p =>
            {
                var en = p.Translations.SingleOrDefault(t => t.Language == "en");
                return (IReadOnlyList<string>)new[] { p.Sku, p.Name, S(p.Description), S(p.Materials), S(en?.Name), S(en?.Description), S(en?.Materials),
                    S(p.WidthCm), S(p.HeightCm), S(p.DepthCm), S(p.Price), CategoryName(p.CategoryN, lookups),
                    string.Join("\n", p.ProductSubCategories.OrderBy(s => s.SubCategoryN).Select(s => SubcategoryName(s.SubCategoryN, lookups))),
                    OptionName(p.OptionKind), Yes(p.IsService), Yes(p.IsCustomizable), Yes(p.IsFeatured), Yes(p.IsStaffOnly), Yes(p.IsActive) };
            }).ToList()));
            result.Add(new("Варианти", VariantHeaders, selected.SelectMany(p => p.Variants.OrderBy(v => v.N).Select(v =>
            {
                var color = lookups.Colors.SingleOrDefault(c => c.N == v.CatalogColorN)
                    ?? throw new InvalidDataException($"Не е намерен цветът на вариант {v.Sku}. Проверете картотеката преди експорт.");
                return (IReadOnlyList<string>)new[] { p.Sku, v.Sku, FabricName(color.FabricN, lookups), color.Name, S(v.Surcharge), Yes(v.IsDefault), Yes(v.IsActive) };
            })).ToList()));
            result.Add(new("Доплащания", FabricHeaders, selected.SelectMany(p => p.FabricSurcharges.OrderBy(f => f.FabricN).Select(f =>
                (IReadOnlyList<string>)new[] { p.Sku, FabricName(f.FabricN, lookups), S(f.Surcharge) })).ToList()));
            result.AddRange(References(lookups));
        }
        result.Add(new("Инструкции", ["Правила"], Instructions(stock).Select(s => (IReadOnlyList<string>)new[] { s }).ToList()));
        var metadata = new List<IReadOnlyList<string>> { new[] { "2", stock ? "наличности" : "каталог", "", "", "", "", "" } };
        foreach (var p in selected)
        {
            metadata.Add(["2", stock ? "наличности" : "каталог", p.Sku, p.Sku, S(p.N), "0", Convert.ToBase64String(p.RowVersion)]);
            foreach (var v in p.Variants.OrderBy(v => v.N))
                metadata.Add(["2", stock ? "наличности" : "каталог", p.Sku, v.Sku, S(p.N), S(v.N), Convert.ToBase64String(p.RowVersion)]);
        }
        result.Add(new(MetadataName, MetadataHeaders, metadata, Hidden: true));
        return result;
    }

    public static List<int> GetProductIds(IReadOnlyList<CatalogSheet> sheets)
    {
        var metadata = ReadMetadata(sheets);
        var sheet = Sheet(sheets, metadata.Stock ? "Наличности" : "Продукти", metadata.Stock ? StockHeaders : ProductHeaders);
        var codes = Rows(sheet).Select(r => ProductSku.Normalize(r.Text(metadata.Stock ? "Код на продукта" : "Артикулен код"))).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (codes.Count > MaxProducts) throw new InvalidDataException($"Един импорт поддържа до {MaxProducts} продукта.");
        return metadata.Links.Values.Where(m => codes.Contains(m.ProductSku)).Select(m => m.ProductId).Distinct().ToList();
    }

    public static List<CatalogImportRow> Parse(IReadOnlyList<CatalogSheet> sheets, bool stock, IReadOnlyDictionary<int, Product> current, CatalogLookups? lookups = null)
    {
        var metadata = ReadMetadata(sheets);
        if (metadata.Stock != stock) throw new InvalidDataException("Файлът е за друга операция. Изтеглете нов файл за избраната операция.");
        lookups ??= DeriveLookups(current.Values.ToList());
        return stock ? ParseStock(Sheet(sheets, "Наличности", StockHeaders), metadata, current) : ParseCatalog(sheets, metadata, current, lookups);
    }

    private static List<CatalogImportRow> ParseCatalog(IReadOnlyList<CatalogSheet> sheets, Metadata metadata, IReadOnlyDictionary<int, Product> current, CatalogLookups lookups)
    {
        var parsed = new List<CatalogImportRow>();
        var entries = new Dictionary<string, CatalogImportRow>(StringComparer.OrdinalIgnoreCase);
        var codes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in Rows(Sheet(sheets, "Продукти", ProductHeaders)))
        {
            if (parsed.Count >= MaxProducts) throw row.Error("Артикулен код", $"допускат се най-много {MaxProducts} продукта.");
            var sku = row.Code("Артикулен код");
            if (!codes.Add(sku)) throw row.Error("Артикулен код", "кодът присъства повече от веднъж.");
            var link = ProductLink(metadata, sku, row, false);
            var old = link == null ? null : Current(current, link, row);
            if (link == null && current.Values.Any(p => p.Sku.Equals(sku, StringComparison.OrdinalIgnoreCase)))
                throw row.Error("Артикулен код", "служебната връзка за съществуващия продукт липсва. Изтеглете нов експорт.");
            var f = old == null ? new AdminProductFormViewModel() : FromProduct(old);
            f.Sku = sku; f.RowVersion = link?.Version; f.Name = row.Text("Наименование");
            f.Description = row.Optional("Описание"); f.Materials = row.Optional("Материали");
            f.EnglishName = row.Optional("Наименование на английски"); f.EnglishDescription = row.Optional("Описание на английски"); f.EnglishMaterials = row.Optional("Материали на английски");
            f.WidthCm = row.Decimal("Ширина (см)", true); f.HeightCm = row.Decimal("Височина (см)", true); f.DepthCm = row.Decimal("Дълбочина (см)", true);
            f.Price = row.Decimal("Цена (€)")!.Value;
            f.CategoryN = row.Text("Категория").Length == 0 ? null : Resolve(lookups.Categories, c => c.Name, row, "Категория").N;
            f.SelectedSubCategoryNs = [];
            foreach (var name in row.Text("Подкатегории").Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            {
                if (!f.CategoryN.HasValue) throw row.Error("Подкатегории", "първо посочете категория.");
                var subcategory = Resolve(lookups.Subcategories.Where(s => s.CategoryN == f.CategoryN), s => s.Name, row, "Подкатегории", name);
                if (f.SelectedSubCategoryNs.Contains(subcategory.N)) throw row.Error("Подкатегории", $"„{name}“ е посочена повече от веднъж.");
                f.SelectedSubCategoryNs.Add(subcategory.N);
            }
            f.OptionKind = NormalizeName(row.Text("Вид варианти")) switch
            {
                "БЕЗ ВАРИАНТИ" => ProductOptionKind.None, "ЦВЯТ" => ProductOptionKind.Color, "ДАМАСКА" => ProductOptionKind.Fabric,
                _ => throw row.Error("Вид варианти", "въведете „Без варианти“, „Цвят“ или „Дамаска“.")
            };
            if (old != null && f.OptionKind != old.OptionKind) throw row.Error("Вид варианти", "видът на вариантите на съществуващ продукт се променя от продуктовия редактор.");
            f.IsService = row.Bool("Услуга"); f.IsCustomizable = row.Bool("По поръчка"); f.IsFeatured = row.Bool("Препоръчан");
            f.IsStaffOnly = row.Bool("Само за служители"); f.IsActive = row.Bool("Активен");
            if (old != null && old.IsService != f.IsService) throw row.Error("Услуга", "видът стока/услуга не може да се променя.");
            if (f.IsService && (f.Materials != null || f.EnglishMaterials != null || f.WidthCm.HasValue || f.HeightCm.HasValue || f.DepthCm.HasValue ||
                f.OptionKind != ProductOptionKind.None || f.IsCustomizable || f.IsFeatured || f.IsStaffOnly != (old?.IsStaffOnly ?? false)))
                throw row.Error("Услуга", "услугите нямат материали, размери, варианти, изработка или препоръчване; служебната видимост се запазва.");
            var entry = new CatalogImportRow(f, row.Location);
            for (var i = 0; i < ProductFields.Length; i++) entry.FieldLocations[ProductFields[i]] = row.Location + ", " + ProductHeaders[i];
            entry.FieldLocations["RowVersion"] = row.Location + ", Артикулен код";
            entries.Add(sku, entry); parsed.Add(entry);
        }
        var seenColors = new HashSet<(string, int)>();
        foreach (var row in Rows(Sheet(sheets, "Варианти", VariantHeaders)))
        {
            var parent = row.Code("Код на продукта");
            if (!entries.TryGetValue(parent, out var entry)) throw row.Error("Код на продукта", "липсва редът на продукта в лист „Продукти“.");
            var f = entry.Form;
            if (f.IsService) throw row.Error("Код на продукта", "услугите нямат варианти.");
            var sku = row.Code("Артикулен код");
            if (!codes.Add(sku)) throw row.Error("Артикулен код", "кодът се повтаря във файла.");
            int? fabric = row.Text("Дамаска").Length == 0 ? null : Resolve(lookups.Fabrics, x => x.Name, row, "Дамаска").N;
            var color = Resolve(lookups.Colors.Where(c => c.FabricN == fabric), c => c.Name, row, "Цвят");
            if (!seenColors.Add((parent, color.N))) throw row.Error("Цвят", "цветът присъства повече от веднъж за продукта.");
            metadata.Links.TryGetValue(sku, out var link);
            if (link != null && (link.VariantId == 0 || link.ProductSku != parent || link.ProductId != f.N))
                throw row.Error("Артикулен код", "вариантът не принадлежи към този продукт. Изтеглете нов експорт.");
            var v = link == null ? null : f.Variants.SingleOrDefault(v => v.N == link.VariantId && string.Equals(v.Sku, sku, StringComparison.OrdinalIgnoreCase));
            if (link != null && v == null) throw row.Error("Артикулен код", "вариантът е променен или вече не съществува. Изтеглете нов експорт.");
            if (v != null && v.CatalogColorN != color.N) throw row.Error("Цвят", "цветът на съществуващ вариант не може да се променя; добавете нов вариант.");
            if (v == null && f.Variants.Any(v => v.CatalogColorN == color.N || string.Equals(v.Sku, sku, StringComparison.OrdinalIgnoreCase)))
                throw row.Error("Артикулен код", "вариантът вече съществува. Запазете кода му и използвайте нов експорт.");
            v ??= new AdminProductVariantViewModel { CatalogColorN = color.N };
            v.Sku = sku; v.Surcharge = row.Decimal("Доплащане (€)")!.Value; v.IsDefault = row.Bool("Основен"); v.IsActive = row.Bool("Активен");
            if (link == null) f.Variants.Add(v);
            var index = f.Variants.IndexOf(v);
            foreach (var mapping in new[] { ("N", "Артикулен код"), ("Sku", "Артикулен код"), ("CatalogColorN", "Цвят"), ("Surcharge", "Доплащане (€)"), ("IsDefault", "Основен"), ("IsActive", "Активен") })
                entry.FieldLocations[$"Variants[{index}].{mapping.Item1}"] = row.Location + ", " + mapping.Item2;
        }
        var seenFabrics = new HashSet<(string, int)>();
        foreach (var row in Rows(Sheet(sheets, "Доплащания", FabricHeaders)))
        {
            var parent = row.Code("Код на продукта");
            if (!entries.TryGetValue(parent, out var entry)) throw row.Error("Код на продукта", "липсва редът на продукта в лист „Продукти“.");
            var f = entry.Form;
            if (f.IsService) throw row.Error("Код на продукта", "услугите нямат дамаски.");
            var fabric = Resolve(lookups.Fabrics, x => x.Name, row, "Дамаска");
            if (!seenFabrics.Add((parent, fabric.N))) throw row.Error("Дамаска", "дамаската присъства повече от веднъж за продукта.");
            var fee = f.FabricSurcharges.SingleOrDefault(s => s.FabricN == fabric.N);
            if (fee == null) { fee = new() { FabricN = fabric.N }; f.FabricSurcharges.Add(fee); }
            fee.Surcharge = row.Decimal("Доплащане (€)")!.Value;
            var index = f.FabricSurcharges.IndexOf(fee);
            entry.FieldLocations[$"FabricSurcharges[{index}].FabricN"] = row.Location + ", Дамаска";
            entry.FieldLocations[$"FabricSurcharges[{index}].Surcharge"] = row.Location + ", Доплащане (€)";
        }
        return parsed;
    }

    private static List<CatalogImportRow> ParseStock(CatalogSheet sheet, Metadata metadata, IReadOnlyDictionary<int, Product> current)
    {
        var forms = new Dictionary<int, CatalogImportRow>();
        var supplied = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in Rows(sheet))
        {
            var parent = row.Code("Код на продукта"); var sku = row.Code("Артикулен код");
            if (!supplied.Add(sku)) throw row.Error("Артикулен код", "наличността е посочена повече от веднъж.");
            if (!metadata.Links.TryGetValue(sku, out var link) || link.ProductSku != parent)
                throw row.Error("Артикулен код", "кодът не съответства на експортирания продукт или вариант. Изтеглете нов файл.");
            var parentLink = ProductLink(metadata, parent, row, true)!;
            var old = Current(current, parentLink, row);
            if (old.IsService) throw row.Error("Код на продукта", "услугите нямат складова наличност.");
            if (!forms.TryGetValue(old.N, out var entry))
            { entry = new(FromProduct(old), row.Location); entry.Form.RowVersion = parentLink.Version; entry.FieldLocations["RowVersion"] = row.Location + ", Артикулен код"; forms.Add(old.N, entry); }
            var quantity = row.Int("Количество", true);
            if (quantity is < 0 or > 1_000_000) throw row.Error("Количество", "допустима наличност: от 0 до 1 000 000 или празно за неизвестна.");
            if (link.VariantId == 0)
            {
                if (old.OptionKind != ProductOptionKind.None) throw row.Error("Артикулен код", "наличността за продукт с варианти се въвежда по конкретен вариант.");
                entry.Form.StockQuantity = quantity; entry.FieldLocations["StockQuantity"] = row.Location + ", Количество";
            }
            else
            {
                var variant = entry.Form.Variants.SingleOrDefault(v => v.N == link.VariantId && string.Equals(v.Sku, sku, StringComparison.OrdinalIgnoreCase));
                if (variant == null) throw row.Error("Артикулен код", "вариантът е променен или не принадлежи към продукта. Изтеглете нов файл.");
                variant.StockQuantity = quantity;
                entry.FieldLocations[$"Variants[{entry.Form.Variants.IndexOf(variant)}].StockQuantity"] = row.Location + ", Количество";
            }
        }
        if (forms.Count > MaxProducts) throw new InvalidDataException($"Наличности: допускат се най-много {MaxProducts} продукта.");
        return forms.Values.ToList();
    }

    private sealed record Link(int ProductId, int VariantId, string ProductSku, string Sku, string Version);
    private sealed record Metadata(bool Stock, Dictionary<string, Link> Links);
    private static Metadata ReadMetadata(IReadOnlyList<CatalogSheet> sheets)
    {
        if (sheets.Select(s => s.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != sheets.Count) throw new InvalidDataException("Имената на листовете трябва да са различни.");
        var rows = Rows(Sheet(sheets, MetadataName, MetadataHeaders)).ToList();
        if (rows.Count == 0 || rows[0].Text("Версия") != "2" || rows[0].Text("Операция") is not ("каталог" or "наличности") || MetadataHeaders.Skip(2).Any(h => rows[0].Text(h).Length != 0))
            throw new InvalidDataException("Файлът е в стар или променен формат. Изтеглете нов експорт от Алгара.");
        var mode = rows[0].Text("Операция"); var stock = mode == "наличности";
        var allowed = stock ? new[] { "Наличности", "Инструкции", MetadataName } : new[] { "Продукти", "Варианти", "Доплащания", "Инструкции", "Категории", "Подкатегории", "Цветове", "Дамаски", MetadataName };
        if (sheets.Any(s => !allowed.Contains(s.Name, StringComparer.Ordinal))) throw new InvalidDataException("Файлът съдържа непознат лист. Използвайте нов експорт от Алгара.");
        var links = new Dictionary<string, Link>(StringComparer.OrdinalIgnoreCase); var identities = new HashSet<(int, int)>();
        foreach (var row in rows.Skip(1))
        {
            var product = row.Int("ID на продукт")!.Value; var variant = row.Int("ID на вариант")!.Value;
            var parent = row.Code("Код на продукта"); var sku = row.Code("Артикулен код"); var version = row.Text("Версия на продукта");
            if (row.Text("Версия") != "2" || row.Text("Операция") != mode || product <= 0 || version.Length != 12 ||
                !Convert.TryFromBase64String(version, new byte[8], out var length) || length != 8 || !identities.Add((product, variant)) || !links.TryAdd(sku, new(product, variant, parent, sku, version)))
                throw new InvalidDataException("Служебната информация във файла е повредена или променена. Изтеглете нов експорт.");
        }
        foreach (var link in links.Values)
            if (!links.TryGetValue(link.ProductSku, out var parent) || parent.VariantId != 0 || parent.ProductId != link.ProductId || parent.Version != link.Version || (link.VariantId == 0 && link.Sku != link.ProductSku))
                throw new InvalidDataException("Връзките във файла са повредени или променени. Изтеглете нов експорт.");
        if (links.Values.Select(l => l.ProductId).Distinct().Count() > MaxProducts) throw new InvalidDataException($"Един файл поддържа до {MaxProducts} продукта.");
        return new(stock, links);
    }
    private static Link? ProductLink(Metadata metadata, string sku, Row row, bool required)
    {
        if (!metadata.Links.TryGetValue(sku, out var link)) return required ? throw row.Error("Код на продукта", "продуктът липсва от служебната информация. Изтеглете нов файл.") : null;
        if (link.VariantId != 0 || link.Sku != link.ProductSku) throw row.Error("Артикулен код", "този код е за вариант, а не за продукт.");
        return link;
    }
    private static Product Current(IReadOnlyDictionary<int, Product> current, Link link, Row row)
    {
        if (!current.TryGetValue(link.ProductId, out var p) || !p.Sku.Equals(link.ProductSku, StringComparison.OrdinalIgnoreCase)) throw row.Error("Артикулен код", "продуктът е променен или вече не съществува. Изтеглете нов експорт.");
        return p;
    }
    private static T Resolve<T>(IEnumerable<T> values, Func<T, string> name, Row row, string column, string? supplied = null)
    {
        var wanted = supplied ?? row.Text(column); var matching = values.Where(v => NormalizeName(name(v)) == NormalizeName(wanted)).Take(2).ToList();
        if (matching.Count == 0) throw row.Error(column, $"не е намерено име „{wanted}“. Проверете изписването и справочния лист.");
        if (matching.Count > 1) throw row.Error(column, $"името „{wanted}“ съответства на повече от един запис. Уточнете имената в картотеката и изтеглете нов файл.");
        return matching[0];
    }
    private static CatalogSheet Sheet(IReadOnlyList<CatalogSheet> sheets, string name, string[] headers)
    {
        var sheet = sheets.SingleOrDefault(s => s.Name == name) ?? throw new InvalidDataException($"Липсва лист „{name}“. Използвайте нов експорт от Алгара.");
        if (sheet.Headers.Count != headers.Length || sheet.Headers.Distinct(StringComparer.Ordinal).Count() != headers.Length || headers.Except(sheet.Headers, StringComparer.Ordinal).Any()) throw new InvalidDataException($"{name}: колоните не съответстват на шаблона. Използвайте нов експорт от Алгара.");
        return sheet;
    }
    private static IEnumerable<Row> Rows(CatalogSheet sheet) => sheet.Rows.Select((r, i) => new Row(sheet, r, i + 2)).Where(r => !r.Empty);
    private static string NormalizeName(string value) => Regex.Replace(value.Trim(), @"\s+", " ").ToUpperInvariant();
    private static string Yes(bool value) => value ? "Да" : "";
    private static string S(object? value) => value switch { null => "", IFormattable v => v.ToString(null, Invariant), _ => value.ToString() ?? "" };
    private static string OptionName(ProductOptionKind kind) => kind switch { ProductOptionKind.None => "Без варианти", ProductOptionKind.Color => "Цвят", ProductOptionKind.Fabric => "Дамаска", _ => throw new InvalidDataException("Невалиден вид варианти в каталога.") };
    private static string CategoryName(int? id, CatalogLookups lookups) => id == null ? "" : lookups.Categories.SingleOrDefault(c => c.N == id)?.Name ?? throw new InvalidDataException("Липсва категория в картотеката.");
    private static string SubcategoryName(int id, CatalogLookups lookups) => lookups.Subcategories.SingleOrDefault(c => c.N == id)?.Name ?? throw new InvalidDataException("Липсва подкатегория в картотеката.");
    private static string FabricName(int? id, CatalogLookups lookups) => id == null ? "" : lookups.Fabrics.SingleOrDefault(c => c.N == id)?.Name ?? throw new InvalidDataException("Липсва дамаска в картотеката.");
    private static CatalogLookups DeriveLookups(IReadOnlyList<Product> products)
    {
        var colors = products.SelectMany(p => p.Variants).Where(v => v.Color != null).Select(v => v.Color).DistinctBy(c => c.N).ToList();
        return new(products.Where(p => p.Category != null).Select(p => p.Category!).DistinctBy(c => c.N).ToList(),
            products.SelectMany(p => p.ProductSubCategories).Where(s => s.SubCategory != null).Select(s => s.SubCategory).DistinctBy(s => s.N).ToList(),
            colors, colors.Where(c => c.Fabric != null).Select(c => c.Fabric!).Concat(products.SelectMany(p => p.FabricSurcharges).Where(s => s.Fabric != null).Select(s => s.Fabric)).DistinctBy(f => f.N).ToList());
    }
    private static IEnumerable<CatalogSheet> References(CatalogLookups lookups)
    {
        yield return new("Категории", ["Категория", "Активна"], lookups.Categories.OrderBy(c => c.Name).Select(c => (IReadOnlyList<string>)new[] { c.Name, Yes(c.IsActive) }).ToList());
        yield return new("Подкатегории", ["Категория", "Подкатегория", "Активна"], lookups.Subcategories.OrderBy(c => c.Name).Select(c => (IReadOnlyList<string>)new[] { CategoryName(c.CategoryN, lookups), c.Name, Yes(c.IsActive) }).ToList());
        yield return new("Цветове", ["Дамаска", "Цвят", "Активен"], lookups.Colors.OrderBy(c => c.Name).Select(c => (IReadOnlyList<string>)new[] { FabricName(c.FabricN, lookups), c.Name, Yes(c.IsActive) }).ToList());
        yield return new("Дамаски", ["Дамаска", "Активна"], lookups.Fabrics.OrderBy(f => f.Name).Select(f => (IReadOnlyList<string>)new[] { f.Name, Yes(f.IsActive) }).ToList());
    }
    private static IEnumerable<string> Instructions(bool stock)
    {
        yield return "Запазете файла като .xlsx, без да преименувате листовете и колоните. Формули не се приемат — поставете изчислените стойности.";
        yield return "Продуктите и вариантите се разпознават по артикулния код. Съществуващи кодове се променят от продуктовия редактор. Нов код в каталоговия файл означава нов артикул.";
        yield return "Файлът пази скрита служебна информация за проверка на по-нови промени. Не я редактирайте и не прехвърляйте само видимите листове в нов файл. При остарял файл направете нов експорт.";
        yield return "Липсващ ред не изтрива продукт, вариант или доплащане. Празна незадължителна клетка изчиства стойността. Преди запис се показва преглед на промените.";
        if (stock)
        {
            yield return "Количество е новото абсолютно физическо количество, включително резервираните бройки; не е добавка или свободна наличност.";
            yield return "Празно Количество означава неизвестна наличност, а 0 — известна нулева наличност. За вариант използвайте неговия артикулен код. Услугите нямат наличност.";
            yield return "Цени и продуктови данни не се променят чрез тази операция.";
        }
        else
        {
            yield return "Категория, Подкатегории, Дамаска и Цвят се попълват по име от справочните листове. Грешно или двусмислено име се отхвърля с точния лист, ред и колона; не се създава автоматично нова категория или дамаска.";
            yield return "При няколко подкатегории въведете всяко име на отделен ред в същата клетка (Alt+Enter в Excel). Всички трябва да принадлежат към избраната категория.";
            yield return "Вид варианти: Без варианти, Цвят или Дамаска. При Цвят колоната Дамаска във Варианти е празна; при Дамаска се попълват и Дамаска, и Цвят.";
            yield return "Отметките Услуга, По поръчка, Препоръчан, Само за служители, Активен и Основен приемат Да за включено или празна клетка за изключено.";
            yield return "Цените и доплащанията са в евро; размерите са в сантиметри. Десетичен разделител: точка или запетая, без разделители за хиляди.";
            yield return "За нов продукт добавете ред с нов уникален код, наименование, цена и вид варианти. За активен продукт попълнете Да в Активен. Вариантите и доплащанията използват неговия Код на продукта.";
            yield return "Липсващите варианти и доплащания се запазват. За изключване на вариант изчистете Активен и Основен. Дамаските и видът варианти на съществуващ продукт се променят от продуктовия редактор.";
            yield return "При дамаски доплащането във Варианти е 0; общото доплащане се задава в Доплащания. Основният активен вариант трябва да е без доплащане.";
            yield return "Снимки, куриерски колети, промоции и складови количества се запазват. Новите продукти са без снимки, куриерски настройки и известна наличност.";
        }
    }
    private sealed class Row(CatalogSheet sheet, IReadOnlyList<string> values, int number)
    {
        public bool Empty => values.All(string.IsNullOrWhiteSpace);
        public string Location => $"{sheet.Name}, ред {number}";
        public InvalidDataException Error(string column, string text) => new($"{Location}, {column}: {text}");
        public string Text(string column) { var i = sheet.Headers.ToList().IndexOf(column); return i >= 0 && i < values.Count ? values[i].Trim() : ""; }
        public string? Optional(string column) { var value = Text(column); return value.Length == 0 ? null : value; }
        public string Code(string column) { var value = ProductSku.Normalize(Text(column)); return ProductSku.IsValid(value) ? value : throw Error(column, "въведете валиден артикулен код (латиница, цифри, тире или долна черта)."); }
        public int? Int(string column, bool optional = false)
        {
            var text = Text(column); if (optional && text.Length == 0) return null;
            if (!int.TryParse(text, NumberStyles.AllowLeadingSign, Invariant, out var value) || value < 0) throw Error(column, "въведете неотрицателно цяло число.");
            return value;
        }
        public decimal? Decimal(string column, bool optional = false)
        {
            var text = Text(column); if (optional && text.Length == 0) return null;
            if (text.Contains(',') && text.Contains('.') || !decimal.TryParse(text.Replace(',', '.'), NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, Invariant, out var value)) throw Error(column, "въведете число без разделител за хиляди.");
            return value;
        }
        public bool Bool(string column) => NormalizeName(Text(column)) switch { "ДА" => true, "" => false, _ => throw Error(column, "попълнете „Да“ или оставете клетката празна.") };
    }
}
