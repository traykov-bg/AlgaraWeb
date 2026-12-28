using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace Algara.Web.Services.CatalogTransfer;

public enum XlsxColumnFormat { Number, Money, Date }

public sealed record CatalogSheet(string Name, IReadOnlyList<string> Headers, IReadOnlyList<IReadOnlyList<string>> Rows, bool Hidden = false)
{
    // Columns are text unless explicitly formatted. Catalog codes must keep their leading zeros.
    public IReadOnlyDictionary<int, XlsxColumnFormat>? ColumnFormats { get; init; }
    public IReadOnlyDictionary<int, int>? ColumnWidths { get; init; }
    internal IReadOnlyList<string> TitleRows { get; init; } = [];
    internal (int Index, int Max)? CountColumn { get; init; }
}

/// <summary>A bounded SpreadsheetML interchange format. Uploaded formulas are never evaluated.</summary>
public static partial class CatalogXlsx
{
    public const int MaxUploadBytes = 8 * 1024 * 1024;
    public const int MaxExpandedBytes = 16 * 1024 * 1024;
    public const int MaxRowsPerSheet = 5000;
    public const int MaxTotalRows = 10000;
    public const int MaxColumns = 50;
    private static readonly XNamespace S = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private static readonly XNamespace R = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private static readonly XNamespace P = "http://schemas.openxmlformats.org/package/2006/relationships";
    private static readonly XNamespace C = "http://schemas.openxmlformats.org/package/2006/content-types";

    public static byte[] Write(IReadOnlyList<CatalogSheet> sheets)
    {
        if (sheets.Count is < 1 or > 32) throw Invalid("Файлът трябва да съдържа между 1 и 32 листа.");
        if (sheets.All(s => s.Hidden)) throw Invalid("Файлът трябва да съдържа поне един видим лист.");
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var totalRows = 0;
        long textSize = 0;
        foreach (var sheet in sheets)
        {
            ValidateName(sheet.Name);
            if (!names.Add(sheet.Name)) throw Invalid($"Повтарящ се лист: {sheet.Name}.");
            ValidateHeaders(sheet.Name, sheet.Headers);
            foreach (var title in sheet.TitleRows) ValidateText(title);
            var rowCount = sheet.Rows.Count + sheet.TitleRows.Count;
            totalRows += rowCount;
            if (rowCount > MaxRowsPerSheet || totalRows > MaxTotalRows)
                throw Invalid("Експортът надвишава 5000 реда в лист или 10000 реда общо. Стеснете филтрите.");
            foreach (var row in sheet.Rows)
            {
                if (row.Count != sheet.Headers.Count) throw Invalid($"Лист „{sheet.Name}“: броят клетки не съвпада с колоните.");
                foreach (var value in row)
                {
                    ValidateText(value);
                    // Bound allocations before constructing the worksheet XML tree.
                    textSize += Encoding.UTF8.GetByteCount(value) + 64;
                    if (textSize > MaxExpandedBytes) throw Invalid("Експортът съдържа твърде много данни. Стеснете филтрите.");
                }
            }
        }

        using var output = new MemoryStream();
        using (var zip = new ZipArchive(output, ZipArchiveMode.Create, true))
        {
            SaveXml(zip, "[Content_Types].xml", new XElement(C + "Types",
                new XElement(C + "Default", new XAttribute("Extension", "rels"), new XAttribute("ContentType", "application/vnd.openxmlformats-package.relationships+xml")),
                new XElement(C + "Default", new XAttribute("Extension", "xml"), new XAttribute("ContentType", "application/xml")),
                ContentType("/xl/workbook.xml", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"),
                ContentType("/xl/styles.xml", "application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml"),
                sheets.Select((_, i) => ContentType($"/xl/worksheets/sheet{i + 1}.xml", "application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"))));
            SaveXml(zip, "_rels/.rels", new XElement(P + "Relationships", Relationship("rId1", "officeDocument", "xl/workbook.xml")));
            SaveXml(zip, "xl/workbook.xml", new XElement(S + "workbook", new XAttribute(XNamespace.Xmlns + "r", R),
                new XElement(S + "bookViews", new XElement(S + "workbookView", new XAttribute("activeTab", sheets.ToList().FindIndex(sheet => !sheet.Hidden)))),
                new XElement(S + "sheets", sheets.Select((sheet, i) => new XElement(S + "sheet", new XAttribute("name", sheet.Name),
                    new XAttribute("sheetId", i + 1), new XAttribute(R + "id", $"rId{i + 1}"),
                    sheet.Hidden ? new XAttribute("state", "veryHidden") : null)))));
            SaveXml(zip, "xl/_rels/workbook.xml.rels", new XElement(P + "Relationships",
                sheets.Select((_, i) => Relationship($"rId{i + 1}", "worksheet", $"worksheets/sheet{i + 1}.xml")),
                Relationship("styles", "styles", "styles.xml")));
            var countInput = sheets.Any(s => s.CountColumn.HasValue);
            SaveXml(zip, "xl/styles.xml", Styles(countInput || sheets.Any(s => s.ColumnFormats is { Count: > 0 }), countInput));
            foreach (var (sheet, index) in sheets.Select((s, i) => (s, i)))
            {
                var header = sheet.TitleRows.Count + 1;
                var lastRow = sheet.Rows.Count + header;
                var lastColumn = ColumnName(sheet.Headers.Count);
                SaveXml(zip, $"xl/worksheets/sheet{index + 1}.xml", new XElement(S + "worksheet",
                    new XElement(S + "dimension", new XAttribute("ref", $"A1:{lastColumn}{lastRow}")),
                    new XElement(S + "sheetViews", new XElement(S + "sheetView", new XAttribute("workbookViewId", "0"),
                        new XElement(S + "pane", new XAttribute("ySplit", header), new XAttribute("topLeftCell", $"A{header + 1}"), new XAttribute("activePane", "bottomLeft"), new XAttribute("state", "frozen")))),
                    new XElement(S + "cols", Enumerable.Range(1, sheet.Headers.Count).Select(i => new XElement(S + "col",
                        new XAttribute("min", i), new XAttribute("max", i), new XAttribute("width", ColumnWidth(sheet, i - 1)),
                        new XAttribute("customWidth", "1")))),
                    new XElement(S + "sheetData",
                        sheet.TitleRows.Select((text, i) => MakeRow([text], i + 1, i == 0)),
                        MakeRow(sheet.Headers, header, true),
                        sheet.Rows.Select((row, i) => MakeRow(row, header + i + 1, false, sheet.ColumnFormats, sheet.CountColumn?.Index))),
                    new XElement(S + "autoFilter", new XAttribute("ref", $"A{header}:{lastColumn}{lastRow}")),
                    header == 1 ? null : new XElement(S + "mergeCells", new XAttribute("count", header - 1),
                        Enumerable.Range(1, header - 1).Select(i => new XElement(S + "mergeCell", new XAttribute("ref", $"A{i}:{lastColumn}{i}")))),
                    sheet.CountColumn is { } count && sheet.Rows.Count > 0
                        ? CountValidation(ColumnName(count.Index + 1), header + 1, lastRow, count.Max) : null));
            }
        }
        if (output.Length > MaxUploadBytes) throw Invalid("Експортът е по-голям от 8 MB. Стеснете филтрите.");
        var bytes = output.ToArray();
        using var check = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
        if (check.Entries.Sum(e => e.Length) > MaxExpandedBytes) throw Invalid("Експортът съдържа твърде много данни. Стеснете филтрите.");
        return bytes;
    }

    public static IReadOnlyList<CatalogSheet> Read(Stream stream) => Read(stream, null, 0);

    internal static IReadOnlyList<CatalogSheet> Read(Stream stream, string? titledSheet, int titleRows)
    {
        try { return ReadCore(stream, titledSheet, titleRows); }
        catch (InvalidDataException) { throw; }
        catch (Exception ex) when (ex is XmlException or ArgumentException or FormatException or OverflowException or NotSupportedException)
        { throw new InvalidDataException("Невалиден Excel файл. Използвайте .xlsx, експортиран от Algara.", ex); }
    }

    private static IReadOnlyList<CatalogSheet> ReadCore(Stream stream, string? titledSheet, int titleRows)
    {
        using var compressed = ReadBounded(stream, MaxUploadBytes);
        using var zip = new ZipArchive(compressed, ZipArchiveMode.Read);
        if (zip.Entries.Count is < 1 or > 128 || zip.Entries.Sum(e => e.Length) > MaxExpandedBytes)
            throw Invalid("Excel файлът съдържа твърде много данни.");
        var parts = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        var remaining = MaxExpandedBytes;
        foreach (var entry in zip.Entries)
        {
            if (entry.FullName.EndsWith('/')) continue;
            if (entry.FullName.Contains('\\') || entry.FullName.StartsWith('/') || entry.FullName.Split('/').Any(p => p is ".." or "." or "") ||
                entry.FullName.EndsWith(".bin", StringComparison.OrdinalIgnoreCase) || entry.FullName.Contains("vba", StringComparison.OrdinalIgnoreCase))
                throw Invalid("Файлът съдържа недопустим компонент или макрос.");
            using var source = entry.Open();
            using var data = ReadBounded(source, remaining);
            remaining -= checked((int)data.Length);
            if (!parts.TryAdd(entry.FullName, data.ToArray())) throw Invalid("Файлът съдържа повтарящи се компоненти.");
        }
        foreach (var path in parts.Keys.Where(p => p.EndsWith(".rels", StringComparison.OrdinalIgnoreCase)))
            ReadRelationships(parts, path);
        var types = Document(parts, "[Content_Types].xml");
        if (types.Descendants().Attributes("ContentType").Any(a => a.Value.Contains("macro", StringComparison.OrdinalIgnoreCase) || a.Value.Contains("vba", StringComparison.OrdinalIgnoreCase)))
            throw Invalid("Файлове с макроси не се приемат.");
        var rootRelationships = ReadRelationships(parts, "_rels/.rels");
        var office = rootRelationships.Values.Where(r => r.Type == R.NamespaceName + "/officeDocument").ToArray();
        if (office.Length != 1) throw Invalid("Липсва работна книга в Excel файла.");
        var workbookPath = ResolvePath("", office[0].Target);
        var workbook = Document(parts, workbookPath);
        if (workbook.Root?.Name != S + "workbook") throw Invalid("Неподдържан формат на работната книга.");
        var workbookDirectory = workbookPath[..(workbookPath.LastIndexOf('/') + 1)];
        var relsPath = workbookDirectory + "_rels/" + workbookPath[(workbookPath.LastIndexOf('/') + 1)..] + ".rels";
        var relationships = ReadRelationships(parts, relsPath);
        var stringRelations = relationships.Values.Where(r => r.Type == R.NamespaceName + "/sharedStrings").ToArray();
        if (stringRelations.Length > 1) throw Invalid("Повтаряща се таблица с текстове.");
        var strings = stringRelations.Length == 0 ? [] : Document(parts, ResolvePath(workbookDirectory, stringRelations[0].Target))
            .Root?.Elements(S + "si").Select(ReadText).ToArray() ?? [];
        var sheets = workbook.Root.Element(S + "sheets")?.Elements(S + "sheet").ToArray() ?? [];
        if (sheets.Length is < 1 or > 32) throw Invalid("Файлът трябва да съдържа между 1 и 32 листа.");
        var result = new List<CatalogSheet>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var targets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var totalRows = 0;
        foreach (var sheet in sheets)
        {
            var name = (string?)sheet.Attribute("name") ?? "";
            ValidateName(name);
            var hidden = (string?)sheet.Attribute("state") switch
            {
                null or "visible" => false,
                "hidden" or "veryHidden" => true,
                _ => throw Invalid($"Лист „{name}“ има невалидно състояние на видимост.")
            };
            if (!names.Add(name)) throw Invalid($"Повтарящ се лист: {name}.");
            if (!relationships.TryGetValue((string?)sheet.Attribute(R + "id") ?? "", out var rel) || rel.Type != R.NamespaceName + "/worksheet")
                throw Invalid($"Лист „{name}“ не съдържа таблица.");
            var path = ResolvePath(workbookDirectory, rel.Target);
            if (!targets.Add(path)) throw Invalid("Няколко листа сочат към една таблица.");
            var parsed = ReadSheet(Document(parts, path), name, strings, name == titledSheet ? titleRows : 0);
            totalRows += parsed.Rows.Count + parsed.TitleRows.Count;
            if (totalRows > MaxTotalRows) throw Invalid("Файлът надвишава 10000 реда общо.");
            result.Add(parsed with { Hidden = hidden });
        }
        if (result.All(s => s.Hidden)) throw Invalid("Файлът трябва да съдържа поне един видим лист.");
        return result;
    }

    private static CatalogSheet ReadSheet(XDocument document, string name, string[] strings, int titleRows)
    {
        if (document.Root?.Name != S + "worksheet") throw Invalid($"Лист „{name}“ е невалиден.");
        var dimension = (string?)document.Root.Element(S + "dimension")?.Attribute("ref");
        if (dimension != null)
            foreach (var point in dimension.Split(':')) ParseCellReference(point, name);
        if (document.Descendants(S + "f").FirstOrDefault() is { } formula)
            throw Invalid($"Лист „{name}“, клетка {(string?)formula.Parent?.Attribute("r") ?? "?"}: формула. Заменете я със стойност преди импорт.");
        var rows = new SortedDictionary<int, Dictionary<int, string>>();
        var lastRow = 0;
        foreach (var row in document.Root.Element(S + "sheetData")?.Elements(S + "row") ?? [])
        {
            var rowNumber = row.Attribute("r") == null ? lastRow + 1 : ParsePositive((string)row.Attribute("r")!);
            if (rowNumber <= lastRow || rowNumber > MaxRowsPerSheet + 1) throw Invalid($"Лист „{name}“: невалиден или повтарящ се ред; максимум 5000 реда данни.");
            lastRow = rowNumber;
            var cells = new Dictionary<int, string>();
            var lastColumn = 0;
            foreach (var cell in row.Elements(S + "c"))
            {
                var reference = (string?)cell.Attribute("r");
                var (column, actualRow) = reference == null ? (lastColumn + 1, rowNumber) : ParseCellReference(reference, name);
                if (column <= lastColumn || column > MaxColumns || actualRow != rowNumber)
                    throw Invalid($"Лист „{name}“, ред {rowNumber}: повтаряща се или невалидна колона.");
                lastColumn = column;
                var value = (string?)cell.Element(S + "v") ?? "";
                var type = (string?)cell.Attribute("t") ?? "n";
                var position = $"Лист „{name}“, ред {rowNumber}, колона {ColumnName(column)}";
                value = type switch
                {
                    "inlineStr" => cell.Element(S + "is") is { } inline ? ReadText(inline) : "",
                    "s" => int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var i) && i >= 0 && i < strings.Length
                        ? strings[i] : throw Invalid(position + ": невалиден текстов индекс."),
                    "b" => value switch { "1" => "true", "0" => "false", _ => throw Invalid(position + ": невалидна логическа стойност.") },
                    "n" or "str" => Decode(value),
                    "e" => throw Invalid(position + ": Excel грешка; въведете стойност."),
                    _ => throw Invalid(position + ": неподдържан тип клетка; използвайте текст или число.")
                };
                ValidateText(value);
                cells.Add(column, value);
            }
            rows.Add(rowNumber, cells);
        }
        // A pasted table may start directly with its headers instead of full-width
        // title lines. Still validate that header, all merges and every data cell.
        if (titleRows > 0 && rows.TryGetValue(1, out var first) && first.Any(c => c.Key > 1 && c.Value.Length > 0))
            titleRows = 0;
        if (rows.TakeWhile(r => r.Key <= titleRows).Any(r => r.Value.Any(c => c.Key > 1 && c.Value.Length > 0)))
            throw Invalid($"Лист „{name}“ съдържа данни извън заглавието.");
        var header = titleRows + 1;
        if (!rows.TryGetValue(header, out var headerCells) || headerCells.Count == 0) throw Invalid($"Лист „{name}“: липсват заглавия на ред {header}.");
        var headerWidth = headerCells.Where(c => !string.IsNullOrWhiteSpace(c.Value)).Select(c => c.Key).DefaultIfEmpty(0).Max();
        var headers = Enumerable.Range(1, headerWidth).Select(i => headerCells.GetValueOrDefault(i, "")).ToArray();
        ValidateHeaders(name, headers);
        // Only a declared, full-width title may be merged. Never merge the header or data.
        var titles = Enumerable.Range(1, titleRows).Select(r => rows.GetValueOrDefault(r)?.GetValueOrDefault(1) ?? "").ToArray();
        var allowed = Enumerable.Range(1, titleRows).Select(i => $"A{i}:{ColumnName(headerWidth)}{i}").ToHashSet();
        if (document.Descendants(S + "mergeCell").Any(c => !allowed.Remove((string?)c.Attribute("ref") ?? "")))
            throw Invalid($"Лист „{name}“ съдържа слети клетки.");
        var data = new List<IReadOnlyList<string>>();
        for (var r = header + 1; r <= lastRow; r++)
        {
            var cells = rows.GetValueOrDefault(r) ?? [];
            if (cells.Any(c => c.Key > headerWidth && c.Value.Length > 0)) throw Invalid($"Лист „{name}“, ред {r}: данни в колона без заглавие.");
            data.Add(Enumerable.Range(1, headerWidth).Select(c => cells.GetValueOrDefault(c, "")).ToArray());
        }
        while (data.Count > 0 && data[^1].All(string.IsNullOrEmpty)) data.RemoveAt(data.Count - 1);
        return new CatalogSheet(name, headers, data) { TitleRows = titles };
    }

    private static Dictionary<string, (string Type, string Target)> ReadRelationships(Dictionary<string, byte[]> parts, string path)
    {
        var root = Document(parts, path).Root;
        if (root?.Name != P + "Relationships") throw Invalid("Невалидни връзки в Excel файла.");
        var result = new Dictionary<string, (string, string)>(StringComparer.Ordinal);
        foreach (var rel in root.Elements(P + "Relationship"))
        {
            var id = (string?)rel.Attribute("Id") ?? "";
            var type = (string?)rel.Attribute("Type") ?? "";
            var target = (string?)rel.Attribute("Target") ?? "";
            if ((string?)rel.Attribute("TargetMode") == "External" || type.Contains("externalLink", StringComparison.OrdinalIgnoreCase) ||
                type.Contains("vba", StringComparison.OrdinalIgnoreCase) || type.Contains("oleObject", StringComparison.OrdinalIgnoreCase) ||
                Uri.TryCreate(target, UriKind.Absolute, out var absolute) && !target.StartsWith('/'))
                throw Invalid("Външни връзки, вградени обекти и макроси не се приемат.");
            if (id.Length == 0 || type.Length == 0 || target.Length == 0 || !result.TryAdd(id, (type, target)))
                throw Invalid("Невалидни или повтарящи се връзки в Excel файла.");
        }
        return result;
    }

    private static string ResolvePath(string directory, string target)
    {
        if (target.Contains('\\') || target.Contains('%') || target.Contains('?') || target.Contains('#') || target.Contains(':'))
            throw Invalid("Невалиден път до компонент в Excel файла.");
        var pieces = new List<string>();
        foreach (var part in (target.StartsWith('/') ? target[1..] : directory + target).Split('/'))
        {
            if (part == ".") continue;
            if (part == "..")
            {
                if (pieces.Count == 0) throw Invalid("Невалиден път до компонент в Excel файла.");
                pieces.RemoveAt(pieces.Count - 1);
            }
            else if (part.Length == 0) throw Invalid("Невалиден път до компонент в Excel файла.");
            else pieces.Add(part);
        }
        return string.Join('/', pieces);
    }

    private static XDocument Document(Dictionary<string, byte[]> parts, string path)
    {
        if (!parts.TryGetValue(path, out var bytes)) throw Invalid("Липсва задължителен компонент в Excel файла.");
        using var input = new MemoryStream(bytes, false);
        var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = MaxExpandedBytes };
        using (var probe = XmlReader.Create(input, settings))
            while (probe.Read())
                if (probe.Depth > 64) throw Invalid("Excel файлът съдържа прекалено вложени XML данни.");
        input.Position = 0;
        using var reader = XmlReader.Create(input, settings);
        return XDocument.Load(reader, LoadOptions.None);
    }

    private static MemoryStream ReadBounded(Stream input, int limit)
    {
        var output = new MemoryStream();
        try
        {
            var buffer = new byte[81920];
            int count;
            while ((count = input.Read(buffer, 0, Math.Min(buffer.Length, Math.Max(1, limit - checked((int)output.Length) + 1)))) > 0)
            {
                if (output.Length + count > limit) throw Invalid("Excel файлът надвишава допустимия размер (8 MB файл / 16 MB разархивирани данни).");
                output.Write(buffer, 0, count);
            }
            output.Position = 0;
            return output;
        }
        catch { output.Dispose(); throw; }
    }

    private static (int Column, int Row) ParseCellReference(string value, string name)
    {
        var column = 0;
        var i = 0;
        while (i < value.Length && value[i] is >= 'A' and <= 'Z')
        {
            column = checked(column * 26 + value[i++] - 'A' + 1);
            if (column > MaxColumns) throw Invalid($"Лист „{name}“ надвишава 50 колони.");
        }
        var row = ParsePositive(value[i..]);
        if (column == 0 || row > MaxRowsPerSheet + 1) throw Invalid($"Лист „{name}“ надвишава 5000 реда данни или има невалидна клетка.");
        return (column, row);
    }

    private static int ParsePositive(string value)
        => int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number > 0 ? number : throw Invalid("Невалиден номер на ред в Excel файла.");

    private static string ReadText(XElement element)
    {
        var value = Decode(string.Concat(element.Elements().SelectMany(e => e.Name == S + "t" ? new[] { e } : e.Name == S + "r" ? e.Elements(S + "t") : []).Select(t => t.Value)));
        ValidateText(value);
        return value;
    }

    private static string Decode(string value) => EscapeCode().Replace(value, m => ((char)int.Parse(m.Groups[1].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture)).ToString());
    private static string Encode(string value) => EscapeCode().Replace(value, m => "_x005F_" + m.Value[1..]).Replace("\r", "_x000D_", StringComparison.Ordinal);
    [GeneratedRegex("_x([0-9A-Fa-f]{4})_", RegexOptions.CultureInvariant)] private static partial Regex EscapeCode();

    private static void ValidateText(string value)
    {
        if (value.Length > 32767) throw Invalid("Клетка надвишава допустимите 32767 знака.");
        try { XmlConvert.VerifyXmlChars(value); }
        catch (XmlException ex) { throw new InvalidDataException("Клетка съдържа недопустим контролен знак.", ex); }
    }

    private static void ValidateName(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > 31 || name.IndexOfAny(['[', ']', ':', '*', '?', '/', '\\']) >= 0)
            throw Invalid("Невалидно име на лист.");
        ValidateText(name);
    }

    private static void ValidateHeaders(string name, IReadOnlyList<string> headers)
    {
        if (headers.Count is < 1 or > MaxColumns || headers.Any(string.IsNullOrWhiteSpace) || headers.Distinct(StringComparer.OrdinalIgnoreCase).Count() != headers.Count)
            throw Invalid($"Лист „{name}“: липсващи или повтарящи се заглавия; максимум 50 колони.");
        foreach (var header in headers) ValidateText(header);
    }

    private static string ColumnName(int number)
    {
        var result = "";
        while (number > 0) { number--; result = (char)('A' + number % 26) + result; number /= 26; }
        return result;
    }

    private static int ColumnWidth(CatalogSheet sheet, int column)
        => sheet.ColumnWidths != null && sheet.ColumnWidths.TryGetValue(column, out var width)
            ? width : Math.Clamp(sheet.Headers[column].Length + 4, 16, 38);

    private static XElement CountValidation(string column, int first, int last, int max)
        => new(S + "dataValidations", new XAttribute("count", 1),
            new XElement(S + "dataValidation", new XAttribute("type", "whole"), new XAttribute("operator", "between"),
                new XAttribute("allowBlank", 1), new XAttribute("showErrorMessage", 1),
                new XAttribute("error", $"Въведете цяло число от 0 до {max}."),
                new XAttribute("sqref", $"{column}{first}:{column}{last}"),
                new XElement(S + "formula1", 0), new XElement(S + "formula2", max)));

    private static XElement MakeRow(IReadOnlyList<string> values, int row, bool header,
        IReadOnlyDictionary<int, XlsxColumnFormat>? columnFormats = null, int? countColumn = null)
        => new(S + "row", new XAttribute("r", row), values.Select((value, col) =>
            col == countColumn && value.Length == 0
                ? new XElement(S + "c", new XAttribute("r", ColumnName(col + 1) + row), new XAttribute("s", 5))
                : MakeCell(ColumnName(col + 1) + row, value, header,
                columnFormats != null && columnFormats.TryGetValue(col, out var format) ? format : null)));

    private static XElement MakeCell(string address, string value, bool header, XlsxColumnFormat? format)
    {
        if (format is { } typed && value.Length != 0)
        {
            var (style, number) = typed switch
            {
                XlsxColumnFormat.Date when DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out var day) && day.Year >= 1900
                    => (3, (decimal)day.ToDateTime(TimeOnly.MinValue).ToOADate() - (day < new DateOnly(1900, 3, 1) ? 1m : 0m)),
                XlsxColumnFormat.Number or XlsxColumnFormat.Money when decimal.TryParse(value,
                    NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var parsed)
                    => (typed == XlsxColumnFormat.Money ? 2 : 4, parsed),
                _ => throw Invalid($"Невалидна числова стойност в клетка {address}.")
            };
            return new XElement(S + "c", new XAttribute("r", address), new XAttribute("s", style),
                new XAttribute("t", "n"), new XElement(S + "v", number.ToString(CultureInfo.InvariantCulture)));
        }

        return new XElement(S + "c", new XAttribute("r", address), new XAttribute("s", header ? "1" : "0"),
            new XAttribute("t", "inlineStr"), new XElement(S + "is",
                new XElement(S + "t", new XAttribute(XNamespace.Xml + "space", "preserve"), Encode(value))));
    }

    private static XElement ContentType(string part, string type) => new(C + "Override", new XAttribute("PartName", part), new XAttribute("ContentType", type));
    private static XElement Relationship(string id, string type, string target) => new(P + "Relationship", new XAttribute("Id", id), new XAttribute("Type", R.NamespaceName + "/" + type), new XAttribute("Target", target));
    private static void SaveXml(ZipArchive zip, string path, XElement root)
    {
        using var stream = zip.CreateEntry(path, CompressionLevel.Fastest).Open();
        using var writer = XmlWriter.Create(stream, new XmlWriterSettings { Encoding = new UTF8Encoding(false), CloseOutput = false });
        new XDocument(new XDeclaration("1.0", "utf-8", "yes"), root).Save(writer);
    }

    private static XElement Styles(bool typed, bool countInput) => new(S + "styleSheet",
        typed ? new XElement(S + "numFmts", new XAttribute("count", "1"), new XElement(S + "numFmt",
            new XAttribute("numFmtId", "164"), new XAttribute("formatCode", "yyyy-mm-dd"))) : null,
        new XElement(S + "fonts", new XAttribute("count", "2"), new XElement(S + "font", new XElement(S + "sz", new XAttribute("val", "11")), new XElement(S + "name", new XAttribute("val", "Calibri"))),
            new XElement(S + "font", new XElement(S + "b"), new XElement(S + "color", new XAttribute("rgb", "FFFFFFFF")), new XElement(S + "sz", new XAttribute("val", "11")), new XElement(S + "name", new XAttribute("val", "Calibri")))),
        new XElement(S + "fills", new XAttribute("count", countInput ? 4 : 3), new XElement(S + "fill", new XElement(S + "patternFill", new XAttribute("patternType", "none"))),
            new XElement(S + "fill", new XElement(S + "patternFill", new XAttribute("patternType", "gray125"))),
            new XElement(S + "fill", new XElement(S + "patternFill", new XAttribute("patternType", "solid"), new XElement(S + "fgColor", new XAttribute("rgb", "FF285347")), new XElement(S + "bgColor", new XAttribute("indexed", "64")))),
            countInput ? new XElement(S + "fill", new XElement(S + "patternFill", new XAttribute("patternType", "solid"),
                new XElement(S + "fgColor", new XAttribute("rgb", "FFFCE5AE")), new XElement(S + "bgColor", new XAttribute("indexed", "64")))) : null),
        new XElement(S + "borders", new XAttribute("count", "1"), new XElement(S + "border", new XElement(S + "left"), new XElement(S + "right"), new XElement(S + "top"), new XElement(S + "bottom"), new XElement(S + "diagonal"))),
        new XElement(S + "cellStyleXfs", new XAttribute("count", "1"), new XElement(S + "xf", new XAttribute("numFmtId", "0"), new XAttribute("fontId", "0"), new XAttribute("fillId", "0"), new XAttribute("borderId", "0"))),
        new XElement(S + "cellXfs", new XAttribute("count", countInput ? 6 : typed ? 5 : 2), new XElement(S + "xf", new XAttribute("numFmtId", "49"), new XAttribute("fontId", "0"), new XAttribute("fillId", "0"), new XAttribute("borderId", "0"), new XAttribute("xfId", "0"), new XAttribute("applyNumberFormat", "1")),
            new XElement(S + "xf", new XAttribute("numFmtId", "49"), new XAttribute("fontId", "1"), new XAttribute("fillId", "2"), new XAttribute("borderId", "0"), new XAttribute("xfId", "0"), new XAttribute("applyFont", "1"), new XAttribute("applyFill", "1"), new XAttribute("applyNumberFormat", "1")),
            typed ? new[] { 4, 164, 1 }.Select(id => new XElement(S + "xf", new XAttribute("numFmtId", id),
                new XAttribute("fontId", "0"), new XAttribute("fillId", "0"), new XAttribute("borderId", "0"),
                new XAttribute("xfId", "0"), new XAttribute("applyNumberFormat", "1"))) : null,
            countInput ? new XElement(S + "xf", new XAttribute("numFmtId", 1), new XAttribute("fontId", 0), new XAttribute("fillId", 3),
                new XAttribute("borderId", 0), new XAttribute("xfId", 0), new XAttribute("applyFill", 1), new XAttribute("applyNumberFormat", 1)) : null),
        new XElement(S + "cellStyles", new XAttribute("count", "1"), new XElement(S + "cellStyle", new XAttribute("name", "Normal"), new XAttribute("xfId", "0"), new XAttribute("builtinId", "0"))));

    private static InvalidDataException Invalid(string message) => new(message);
}
