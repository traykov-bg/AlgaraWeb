using System.IO.Compression;
using System.Text;
using System.Xml.Linq;
using Algara.Web.Services.CatalogTransfer;

namespace Algara.UnitTests.Services;

public class CatalogXlsxTests
{
    private static readonly XNamespace S = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private static readonly XNamespace P = "http://schemas.openxmlformats.org/package/2006/relationships";
    private const string SheetPath = "xl/worksheets/sheet1.xml";

    [Fact]
    public void HiddenMetadataRoundTripsWithoutAppearingAsAVisibleWorksheet()
    {
        var original = new CatalogSheet("Служебни данни", ["Версия", "Идентичност"], [["2", "000123:version"]], Hidden: true);
        var bytes = CatalogXlsx.Write([original, new CatalogSheet("Продукти", ["Артикулен код"], [["000123"]])]);
        var actual = CatalogXlsx.Read(new MemoryStream(bytes));
        Assert.True(actual[0].Hidden);
        Assert.False(actual[1].Hidden);
        Assert.Equal(original.Rows[0], actual[0].Rows[0]);
        using var zip = new ZipArchive(new MemoryStream(bytes));
        var workbook = Load(zip, "xl/workbook.xml");
        Assert.Equal("veryHidden", (string?)workbook.Descendants(S + "sheet").First().Attribute("state"));
        Assert.Equal("1", (string?)workbook.Descendants(S + "workbookView").Single().Attribute("activeTab"));
    }

    [Theory]
    [InlineData("hidden")]
    [InlineData("veryHidden")]
    public void ReadsExcelHiddenStatesWhilePreservingMetadataContents(string state)
    {
        var bytes = CatalogXlsx.Write([
            new CatalogSheet("Продукти", ["Артикулен код"], [["000123"]]),
            new CatalogSheet("Служебни данни", ["Версия"], [["2"]])]);
        bytes = Modify(bytes, zip => EditXml(zip, "xl/workbook.xml", x => x.Descendants(S + "sheet").Last().SetAttributeValue("state", state)));
        var sheets = CatalogXlsx.Read(new MemoryStream(bytes));
        Assert.False(sheets[0].Hidden);
        Assert.True(sheets[1].Hidden);
        Assert.Equal("2", sheets[1].Rows[0][0]);
    }

    [Fact]
    public void RejectsAllHiddenWorkbookOnWriteAndRead()
    {
        Assert.Throws<InvalidDataException>(() => CatalogXlsx.Write([new CatalogSheet("Служебни данни", ["Версия"], [["2"]], Hidden: true)]));
        var bytes = Modify(Basic(), zip => EditXml(zip, "xl/workbook.xml", x => x.Descendants(S + "sheet").Single().SetAttributeValue("state", "veryHidden")));
        Assert.Throws<InvalidDataException>(() => CatalogXlsx.Read(new MemoryStream(bytes)));
    }

    [Fact]
    public void RejectsUnknownVisibilityState()
    {
        var bytes = Modify(Basic(), zip => EditXml(zip, "xl/workbook.xml", x => x.Descendants(S + "sheet").Single().SetAttributeValue("state", "surprise")));
        Assert.Throws<InvalidDataException>(() => CatalogXlsx.Read(new MemoryStream(bytes)));
    }

    [Fact]
    public void RoundTripPreservesCodesUnicodeWhitespaceAndLiteralFormulaText()
    {
        string[] row = ["000123", "Диван\r\n  Син", "=HYPERLINK(\"https://example.com\")", "_x000D_ / _x005F_ / €", ""];
        var original = new CatalogSheet("Продукти", ["SKU", "Име", "Бележка", "Текст", "Празно"], [row]);
        var bytes = CatalogXlsx.Write([original]);
        var actual = Assert.Single(CatalogXlsx.Read(new MemoryStream(bytes)));
        Assert.Equal(original.Name, actual.Name);
        Assert.Equal(original.Headers, actual.Headers);
        Assert.Equal(row, Assert.Single(actual.Rows));
        using var zip = new ZipArchive(new MemoryStream(bytes));
        var xml = Load(zip, SheetPath);
        Assert.Empty(xml.Descendants(S + "f"));
        Assert.Equal("frozen", (string?)xml.Descendants(S + "pane").Single().Attribute("state"));
        Assert.Equal("A1:E2", (string?)xml.Descendants(S + "autoFilter").Single().Attribute("ref"));
    }

    [Fact]
    public void TypedExportKeepsSignedMoneyAndDatesNumericWithoutConvertingOtherCells()
    {
        var sheet = new CatalogSheet("Движения", ["Запис", "Дата", "Сума", "Бележка"],
            [["1234567890123456789", "2026-12-05", "-12.34", "=1+2"]])
        {
            ColumnFormats = new Dictionary<int, XlsxColumnFormat> { [1] = XlsxColumnFormat.Date, [2] = XlsxColumnFormat.Money }
        };
        var bytes = CatalogXlsx.Write([sheet]);
        using var zip = new ZipArchive(new MemoryStream(bytes));
        var xml = Load(zip, SheetPath);
        var cells = xml.Descendants(S + "row").Last().Elements(S + "c").ToArray();
        Assert.Equal("1234567890123456789", cells[0].Value);
        Assert.Equal("inlineStr", (string?)cells[0].Attribute("t"));
        Assert.Equal("n", (string?)cells[1].Attribute("t"));
        Assert.Equal("46361", cells[1].Value);
        Assert.Equal("n", (string?)cells[2].Attribute("t"));
        Assert.Equal("-12.34", cells[2].Value);
        Assert.Equal("inlineStr", (string?)cells[3].Attribute("t"));
        Assert.Equal("=1+2", cells[3].Value);
        Assert.Empty(xml.Descendants(S + "f"));
    }

    [Fact]
    public void ReadsExcelSharedStringsRichTextNumericAndBooleanCells()
    {
        var bytes = Modify(Basic(), zip =>
        {
            EditXml(zip, "xl/_rels/workbook.xml.rels", x => x.Root!.Add(new XElement(P + "Relationship",
                new XAttribute("Id", "shared"), new XAttribute("Type", "http://schemas.openxmlformats.org/officeDocument/2006/relationships/sharedStrings"), new XAttribute("Target", "sharedStrings.xml"))));
            Put(zip, "xl/sharedStrings.xml", new XDocument(new XElement(S + "sst", new XElement(S + "si",
                new XElement(S + "r", new XElement(S + "t", "000")), new XElement(S + "r", new XElement(S + "t", "123"))))).ToString());
            EditXml(zip, SheetPath, x =>
            {
                var cells = x.Descendants(S + "row").Last().Elements(S + "c").ToArray();
                cells[0].SetAttributeValue("t", "s"); cells[0].ReplaceNodes(new XElement(S + "v", "0"));
                cells[1].SetAttributeValue("t", "n"); cells[1].ReplaceNodes(new XElement(S + "v", "125.50"));
                cells[2].SetAttributeValue("t", "b"); cells[2].ReplaceNodes(new XElement(S + "v", "1"));
            });
        });
        Assert.Equal(new[] { "000123", "125.50", "true" }, Assert.Single(Assert.Single(CatalogXlsx.Read(new MemoryStream(bytes))).Rows));
    }

    [Fact]
    public void SparseRowsPreserveExcelRowNumbersAndPadEmptyCells()
    {
        var bytes = Modify(Basic(), zip => EditXml(zip, SheetPath, x =>
        {
            var row = x.Descendants(S + "row").Last();
            row.SetAttributeValue("r", "4");
            foreach (var cell in row.Elements(S + "c")) cell.SetAttributeValue("r", ((string)cell.Attribute("r")!)[..1] + "4");
            row.Elements(S + "c").ElementAt(1).Remove();
        }));
        var rows = Assert.Single(CatalogXlsx.Read(new MemoryStream(bytes))).Rows;
        Assert.Equal(3, rows.Count);
        Assert.All(rows.Take(2).SelectMany(r => r), value => Assert.Empty(value));
        Assert.Equal(new[] { "000123", "", "true" }, rows[2]);
    }

    [Theory]
    [InlineData("formula")]
    [InlineData("error")]
    [InlineData("duplicate-cell")]
    [InlineData("duplicate-row")]
    [InlineData("missing-header")]
    [InlineData("duplicate-header")]
    [InlineData("out-of-range-column")]
    [InlineData("dimension-bomb")]
    [InlineData("data-without-header")]
    [InlineData("merged")]
    public void RejectsAmbiguousOrUnsafeWorksheet(string change)
    {
        var bytes = Modify(Basic(), zip => EditXml(zip, SheetPath, x =>
        {
            var rows = x.Descendants(S + "row").ToArray();
            var cell = rows[1].Elements(S + "c").First();
            switch (change)
            {
                case "formula": cell.Add(new XElement(S + "f", "1+2")); break;
                case "error": cell.SetAttributeValue("t", "e"); break;
                case "duplicate-cell": rows[1].Add(new XElement(cell)); break;
                case "duplicate-row": rows[1].AddAfterSelf(new XElement(rows[1])); break;
                case "missing-header": rows[0].Elements(S + "c").ElementAt(1).Remove(); break;
                case "duplicate-header": rows[0].Elements(S + "c").ElementAt(1).Element(S + "is")!.Element(S + "t")!.Value = "SKU"; break;
                case "out-of-range-column": cell.SetAttributeValue("r", "XFD2"); break;
                case "dimension-bomb": x.Root!.Element(S + "dimension")!.SetAttributeValue("ref", "A1:XFD1048576"); break;
                case "data-without-header": rows[0].Elements(S + "c").Last().Remove(); break;
                case "merged": x.Root!.Add(new XElement(S + "mergeCells", new XElement(S + "mergeCell", new XAttribute("ref", "A1:B1")))); break;
            }
        }));
        Assert.Throws<InvalidDataException>(() => CatalogXlsx.Read(new MemoryStream(bytes)));
    }

    [Theory]
    [InlineData("external")]
    [InlineData("macro")]
    [InlineData("dtd")]
    [InlineData("duplicate-part")]
    [InlineData("duplicate-sheet")]
    [InlineData("traversal")]
    public void RejectsUnsafePackageComponents(string change)
    {
        var bytes = Modify(Basic(), zip =>
        {
            switch (change)
            {
                case "external":
                    EditXml(zip, "xl/_rels/workbook.xml.rels", x => x.Root!.Add(new XElement(P + "Relationship", new XAttribute("Id", "external"),
                        new XAttribute("Type", "hyperlink"), new XAttribute("TargetMode", "External"), new XAttribute("Target", "https://example.com")))); break;
                case "macro": Put(zip, "xl/vbaProject.bin", "macro"); break;
                case "dtd": Put(zip, SheetPath, "<!DOCTYPE worksheet [<!ENTITY x SYSTEM 'file:///test'>]><worksheet>&x;</worksheet>"); break;
                case "duplicate-part": using (var writer = new StreamWriter(zip.CreateEntry(SheetPath).Open())) writer.Write("duplicate"); break;
                case "duplicate-sheet": EditXml(zip, "xl/workbook.xml", x => x.Descendants(S + "sheets").Single().Add(new XElement(x.Descendants(S + "sheet").Single()))); break;
                case "traversal": Put(zip, "../bad.xml", "bad"); break;
            }
        });
        Assert.Throws<InvalidDataException>(() => CatalogXlsx.Read(new MemoryStream(bytes)));
    }

    [Fact]
    public void RejectsCompressedAndExpandedSizeLimits()
    {
        Assert.Throws<InvalidDataException>(() => CatalogXlsx.Read(new MemoryStream(new byte[CatalogXlsx.MaxUploadBytes + 1])));
        var zipBomb = Modify(Basic(), zip => Put(zip, "extra.txt", new string('x', CatalogXlsx.MaxExpandedBytes)));
        Assert.True(zipBomb.Length < CatalogXlsx.MaxUploadBytes);
        Assert.Throws<InvalidDataException>(() => CatalogXlsx.Read(new MemoryStream(zipBomb)));
    }

    [Fact]
    public void FormulaErrorIncludesSheetAndRowContext()
    {
        var bytes = Modify(Basic(), zip => EditXml(zip, SheetPath, x => x.Descendants(S + "row").Last().Elements(S + "c").First().SetAttributeValue("t", "e")));
        var error = Assert.Throws<InvalidDataException>(() => CatalogXlsx.Read(new MemoryStream(bytes)));
        Assert.Contains("Продукти", error.Message);
        Assert.Contains("ред 2", error.Message);
        Assert.Contains("колона A", error.Message);
    }

    [Fact]
    public void RejectsInvalidExportAndPreservesEmptySheet()
    {
        Assert.Throws<InvalidDataException>(() => CatalogXlsx.Write([new CatalogSheet("Продукти", ["SKU", "SKU"], [])]));
        Assert.Throws<InvalidDataException>(() => CatalogXlsx.Write([new CatalogSheet("Продукти", ["SKU"], [["a", "b"]])]));
        Assert.Throws<InvalidDataException>(() => CatalogXlsx.Write([new CatalogSheet("Продукти", ["SKU"], [[new string('a', 32768)]])]));
        var bytes = CatalogXlsx.Write([new CatalogSheet("Продукти", ["SKU"], [])]);
        Assert.Empty(Assert.Single(CatalogXlsx.Read(new MemoryStream(bytes))).Rows);
    }

    [Fact]
    public void RejectsExcessiveExportBeforeBuildingTheWorksheetTree()
    {
        var text = new string('a', 32767);
        var rows = Enumerable.Range(0, 1000).Select(_ => (IReadOnlyList<string>)new[] { text }).ToArray();
        var error = Assert.Throws<InvalidDataException>(() => CatalogXlsx.Write([new CatalogSheet("Продукти", ["SKU"], rows)]));
        Assert.Contains("твърде много данни", error.Message);
    }

    [Fact]
    public void RejectsExcessiveXmlDepthEvenInsideAnOtherwiseValidSheet()
    {
        var bytes = Modify(Basic(), zip => EditXml(zip, SheetPath, x =>
        {
            var nested = new XElement("extension");
            for (var i = 0; i < 100; i++) nested = new XElement("extension", nested);
            x.Root!.Add(nested);
        }));
        var error = Assert.Throws<InvalidDataException>(() => CatalogXlsx.Read(new MemoryStream(bytes)));
        Assert.Contains("вложени XML", error.Message);
    }

    private static byte[] Basic() => CatalogXlsx.Write([new CatalogSheet("Продукти", ["SKU", "Price", "Active"], [["000123", "125.50", "true"]])]);
    private static byte[] Modify(byte[] original, Action<ZipArchive> modify)
    {
        using var output = new MemoryStream();
        output.Write(original);
        using (var zip = new ZipArchive(output, ZipArchiveMode.Update, true)) modify(zip);
        return output.ToArray();
    }
    private static XDocument Load(ZipArchive zip, string path) { using var input = zip.GetEntry(path)!.Open(); return XDocument.Load(input); }
    private static void EditXml(ZipArchive zip, string path, Action<XDocument> edit) { var xml = Load(zip, path); edit(xml); Put(zip, path, xml.ToString()); }
    private static void Put(ZipArchive zip, string path, string contents)
    {
        zip.GetEntry(path)?.Delete();
        using var writer = new StreamWriter(zip.CreateEntry(path).Open(), new UTF8Encoding(false));
        writer.Write(contents);
    }
}
