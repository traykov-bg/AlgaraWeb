using System.IO.Compression;
using System.Xml.Linq;
using Algara.Web.Services.CatalogTransfer;

namespace Algara.UnitTests.Services;

public sealed class InventoryWorkbookTests
{
    private static readonly XNamespace S = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private const string Sheet = "xl/worksheets/sheet1.xml";
    private const string Metadata = "xl/worksheets/sheet2.xml";
    private const string Store = "Склад „София“ & магазин";
    private static readonly string Ticket = "ticket_" + new string('A', 450) + "_x000D_";
    private static readonly string[] Headers = ["Код на продукта", "Артикулен код", "Наименование", "Преброено"];
    private static readonly InventoryExcelRow[] Rows =
    [
        new("000101", "000101", "=1+2"),
        new("000201", "000201-B", "Стол · син"),
        new("000201", "000201-R", "Стол · червен")
    ];

    [Fact]
    public void TemplateHasOneVisibleSheetFourColumnsAndNoStoreOrBalanceData()
    {
        var bytes = InventoryWorkbook.Write(Rows);
        using var zip = new ZipArchive(new MemoryStream(bytes));
        var sheetInfo = Assert.Single(Load(zip, "xl/workbook.xml").Descendants(S + "sheet"));
        Assert.Equal("Наличности", (string?)sheetInfo.Attribute("name"));
        Assert.Null(sheetInfo.Attribute("state"));
        Assert.Equal(Sheet, Assert.Single(zip.Entries, e => e.FullName.StartsWith("xl/worksheets/", StringComparison.Ordinal)).FullName);
        var contents = string.Join("\n", zip.Entries.Select(e => Load(zip, e.FullName).ToString()));
        foreach (var forbidden in new[] { "Служебни данни", "Algara.Inventory", "Склад", "Версия на експорта", "По система", "Резерв" })
            Assert.DoesNotContain(forbidden, contents, StringComparison.OrdinalIgnoreCase);

        var sheet = Load(zip, Sheet);
        Assert.Equal("АЛГАРА     /     Инвентаризация", Cell(sheet, "A1").Value);
        Assert.Contains("Празна клетка пропуска реда", Cell(sheet, "A2").Value);
        Assert.Equal("A1:D6", (string?)sheet.Element(S + "dimension")!.Attribute("ref"));
        Assert.Equal("A4", (string?)sheet.Descendants(S + "pane").Single().Attribute("topLeftCell"));
        Assert.Equal("A3:D6", (string?)sheet.Descendants(S + "autoFilter").Single().Attribute("ref"));
        var validation = Assert.Single(sheet.Descendants(S + "dataValidation"));
        Assert.Equal("D4:D6", (string?)validation.Attribute("sqref"));
        Assert.Equal("whole", (string?)validation.Attribute("type"));
        Assert.Equal("1", (string?)validation.Attribute("allowBlank"));
        Assert.Equal("0", (string?)validation.Element(S + "formula1"));
        Assert.Equal("1000000", (string?)validation.Element(S + "formula2"));
        Assert.Equal(Headers, "ABCD".Select(column => Cell(sheet, column + "3").Value));
        Assert.Empty(sheet.Descendants(S + "f"));
        Assert.Equal("=1+2", Cell(sheet, "C4").Value);
        Assert.All(sheet.Descendants(S + "row").Skip(3), row =>
        {
            var cells = row.Elements(S + "c").ToArray();
            Assert.Equal(4, cells.Length);
            Assert.Empty(cells[3].Value);
            Assert.Equal("5", (string?)cells[3].Attribute("s"));
        });

        var parsed = InventoryWorkbook.Read(new MemoryStream(bytes));
        Assert.Null(parsed.Ticket);
        Assert.Equal(Rows.Select(r => r.Sku), parsed.Rows.Select(r => r.Sku));
        Assert.All(parsed.Rows, entry => Assert.Empty(entry.Count));
        Assert.Throws<InvalidDataException>(() => CatalogXlsx.Read(new MemoryStream(bytes)));
    }

    [Theory]
    [InlineData("Наличности")]
    [InlineData("Sheet1")]
    public void PlainFourColumnTableKeepsTheOriginalRowNumbers(string sheetName)
    {
        var bytes = CatalogXlsx.Write([new CatalogSheet(sheetName, Headers, [
            ["000101", "000101", "Стол", "0"], ["", "", "", ""], ["P", "P-1", "Маса", "7"]])]);
        var file = InventoryWorkbook.Read(new MemoryStream(bytes));
        Assert.Null(file.Ticket);
        Assert.Collection(file.Rows,
            row => Assert.Equal(new InventoryExcelEntry(2, "000101", "000101", "0"), row),
            row => Assert.Equal(new InventoryExcelEntry(4, "P", "P-1", "7"), row));
    }

    [Fact]
    public void LegacySixColumnTemplateReturnsItsTicketButReadsOnlyTheLastColumnAsCount()
    {
        var file = InventoryWorkbook.Read(new MemoryStream(Legacy()));
        Assert.Equal(Ticket, file.Ticket);
        Assert.Collection(file.Rows,
            row => Assert.Equal(new InventoryExcelEntry(4, "000101", "000101", "0"), row),
            row => Assert.Equal(new InventoryExcelEntry(5, "000201", "000201-B", ""), row),
            row => Assert.Equal(new InventoryExcelEntry(6, "000201", "000201-R", "8"), row));
    }

    [Fact]
    public void ExcelSharedStringsAndSparseRowsKeepLeadingZerosPhysicalZeroAndSheetRowNumbers()
    {
        var bytes = Edit(zip =>
        {
            const string type = "http://schemas.openxmlformats.org/officeDocument/2006/relationships/sharedStrings";
            Update(zip, "xl/_rels/workbook.xml.rels", root => root.Add(
                new XElement(root.Name.Namespace + "Relationship", new XAttribute("Id", "texts"),
                    new XAttribute("Type", type), new XAttribute("Target", "sharedStrings.xml"))));
            using (var output = zip.CreateEntry("xl/sharedStrings.xml").Open())
                new XElement(S + "sst", new XElement(S + "si", new XElement(S + "t", "000101"))).Save(output);
            Update(zip, Sheet, sheet =>
            {
                Cell(sheet, "B4").SetAttributeValue("t", "s");
                Cell(sheet, "B4").ReplaceNodes(new XElement(S + "v", 0));
                Cell(sheet, "D4").Add(new XElement(S + "v", 0));
                Cell(sheet, "A5").Parent!.Remove();
                Cell(sheet, "D6").Remove();
            });
        });
        var parsed = InventoryWorkbook.Read(new MemoryStream(bytes));
        Assert.Collection(parsed.Rows,
            row => Assert.Equal(new InventoryExcelEntry(4, "000101", "000101", "0"), row),
            row => Assert.Equal(new InventoryExcelEntry(6, "000201", "000201-R", ""), row));
    }

    [Fact]
    public void ReturnsUnrecognizedAndDuplicateCodesAndInvalidCountsToThePreview()
    {
        var bytes = Edit(zip => Update(zip, Sheet, sheet =>
        {
            Cell(sheet, "B4").Descendants(S + "t").Single().Value = " unknown ";
            Cell(sheet, "B6").Descendants(S + "t").Single().Value = "000201-B";
            Cell(sheet, "D4").SetAttributeValue("t", "str");
            Cell(sheet, "D4").Add(new XElement(S + "v", " 2,5 "));
            Cell(sheet, "D5").Add(new XElement(S + "v", -1));
            Cell(sheet, "D6").Add(new XElement(S + "v", 1_000_001));
        }));
        var parsed = InventoryWorkbook.Read(new MemoryStream(bytes));
        Assert.Collection(parsed.Rows,
            row => Assert.Equal(new InventoryExcelEntry(4, "000101", "UNKNOWN", "2,5"), row),
            row => Assert.Equal(new InventoryExcelEntry(5, "000201", "000201-B", "-1"), row),
            row => Assert.Equal(new InventoryExcelEntry(6, "000201", "000201-B", "1000001"), row));
    }

    [Theory]
    [InlineData("formula")]
    [InlineData("title")]
    [InlineData("extra-data")]
    [InlineData("extra-title-cell")]
    [InlineData("metadata-formula")]
    [InlineData("metadata-visible")]
    [InlineData("missing-ticket")]
    [InlineData("wrong-store")]
    [InlineData("version")]
    [InlineData("header")]
    [InlineData("merged-count")]
    [InlineData("no-items")]
    public void RejectsMismatchedOrUnsupportedWorkbook(string fault)
    {
        var bytes = Edit(zip =>
        {
            switch (fault)
            {
                case "formula":
                    Update(zip, Sheet, x => Cell(x, "D4").Add(new XElement(S + "f", "D4+1"), new XElement(S + "v", 13)));
                    break;
                case "title": Update(zip, Sheet, x => Cell(x, "A1").Descendants(S + "t").Single().Value = "Друго"); break;
                case "extra-data":
                    Update(zip, Sheet, x => Cell(x, "D4").AddAfterSelf(new XElement(S + "c",
                        new XAttribute("r", "E4"), new XElement(S + "v", 1))));
                    break;
                case "extra-title-cell":
                    Update(zip, Sheet, x => Cell(x, "A2").AddAfterSelf(new XElement(S + "c",
                        new XAttribute("r", "B2"), new XElement(S + "v", 1))));
                    break;
                case "metadata-formula":
                    Update(zip, Metadata, x => Cell(x, "C2").Add(new XElement(S + "f", "A2")));
                    break;
                case "metadata-visible":
                    Update(zip, "xl/workbook.xml", x => x.Descendants(S + "sheet").Last().Attribute("state")!.Remove());
                    break;
                case "missing-ticket": Update(zip, Metadata, x => Cell(x, "C2").Remove()); break;
                case "wrong-store": Update(zip, Metadata, x => Cell(x, "B2").Descendants(S + "t").Single().Value = "Друг"); break;
                case "version": Update(zip, Metadata, x => Cell(x, "A2").Descendants(S + "t").Single().Value = "old"); break;
                case "header": Update(zip, Sheet, x => Cell(x, "D3").Descendants(S + "t").Single().Value = "Свободни"); break;
                case "merged-count": Update(zip, Sheet, x => x.Descendants(S + "mergeCell").First().SetAttributeValue("ref", "D4:D5")); break;
                case "no-items": Update(zip, Sheet, x => x.Descendants(S + "row").Skip(3).Remove()); break;
            }
        }, legacy: fault is "metadata-formula" or "metadata-visible" or "missing-ticket" or "wrong-store" or "version");
        Assert.Throws<InvalidDataException>(() => InventoryWorkbook.Read(new MemoryStream(bytes)));
    }

    [Fact]
    public void RejectsLegacyCatalogStockSheetAndEnforcesBothProductAndVariantLimits()
    {
        var legacy = CatalogXlsx.Write([new CatalogSheet("Наличности",
            ["Код на продукта", "Артикулен код", "Наименование", "Количество"], [["A", "A", "Стол", "1"]])]);
        Assert.Throws<InvalidDataException>(() => InventoryWorkbook.Read(new MemoryStream(legacy)));
        var blank = new CatalogSheet("Наличности", Headers, [["A", "A", "Стол", ""]]);
        var extra = new CatalogSheet("Служебни данни", ["Данни"], [["123"]], Hidden: true);
        Assert.Throws<InvalidDataException>(() => InventoryWorkbook.Read(new MemoryStream(CatalogXlsx.Write([blank, extra]))));
        Assert.Throws<InvalidDataException>(() => InventoryWorkbook.Read(new MemoryStream(CatalogXlsx.Write([LegacyData()]))));
        Assert.Throws<InvalidDataException>(() => InventoryWorkbook.Write([]));
        var manyProducts = Enumerable.Range(1, CatalogWorkbook.MaxProducts + 1)
            .Select(i => Rows[0] with { Code = $"P{i}", Sku = $"P{i}" }).ToArray();
        Assert.Throws<InvalidDataException>(() => InventoryWorkbook.Write(manyProducts));
        var tooMany = CatalogXlsx.Write([new CatalogSheet("Наличности", Headers,
            manyProducts.Select(r => new[] { r.Code, r.Sku, r.Name, "1" }).ToArray())]);
        Assert.Throws<InvalidDataException>(() => InventoryWorkbook.Read(new MemoryStream(tooMany)));
        var manyVariants = Enumerable.Range(1, InventoryWorkbook.MaxRows + 1)
            .Select(i => Rows[0] with { Sku = $"V{i}" }).ToArray();
        Assert.Throws<InvalidDataException>(() => InventoryWorkbook.Write(manyVariants));
    }

    private static XElement Cell(XElement root, string address) =>
        root.Descendants(S + "c").Single(c => (string?)c.Attribute("r") == address);

    private static XElement Load(ZipArchive zip, string path)
    {
        using var stream = zip.GetEntry(path)!.Open();
        return XElement.Load(stream);
    }

    private static void Update(ZipArchive zip, string path, Action<XElement> mutate)
    {
        var root = Load(zip, path);
        mutate(root);
        zip.GetEntry(path)!.Delete();
        using var stream = zip.CreateEntry(path).Open();
        root.Save(stream);
    }

    private static CatalogSheet LegacyData() => new("Наличности",
        ["Код на продукта", "Артикулен код", "Наименование", "По система", "Резервирани", "Преброено"],
        [
            ["000101", "000101", "Стол", "999", "99", "0"],
            ["000201", "000201-B", "Стол · син", "55", "4", ""],
            ["000201", "000201-R", "Стол · червен", "0", "0", "8"]
        ])
    {
        TitleRows = [$"АЛГАРА     /     Инвентаризация     ·     {Store}",
            "Попълнете „Преброено“ с всички бройки, включително резервираните. Празно пропуска реда. Въведете 0 при липса."],
        ColumnFormats = new Dictionary<int, XlsxColumnFormat> { [3] = XlsxColumnFormat.Number, [4] = XlsxColumnFormat.Number },
        CountColumn = (5, 1_000_000)
    };

    private static byte[] Legacy() => CatalogXlsx.Write([
        LegacyData(),
        new CatalogSheet("Служебни данни", ["Формат", "Склад", "Версия на експорта"],
            [["Algara.Inventory.1", Store, Ticket]], Hidden: true)
    ]);

    private static byte[] Edit(Action<ZipArchive> mutate, bool legacy = false)
    {
        using var stream = new MemoryStream();
        stream.Write(legacy ? Legacy() : InventoryWorkbook.Write(Rows));
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Update, true)) mutate(zip);
        return stream.ToArray();
    }
}
