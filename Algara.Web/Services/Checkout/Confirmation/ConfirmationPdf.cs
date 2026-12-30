using System.Globalization;
using Algara.Data.Models;
using Algara.Web.Services.Email;
using PdfSharp.Drawing;
using PdfSharp.Fonts;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;

namespace Algara.Web.Services.Checkout;

// All pages are composed in memory. Only the blank, Unicode-capable withdrawal form is prebuilt.
internal sealed partial class ConfirmationPdf : IDisposable
{
    private const double Left = 39, Right = 556, Width = Right - Left;
    private static readonly CultureInfo Bg = CultureInfo.GetCultureInfo("bg-BG");
    private static readonly XBrush Ink = Color(0x2C2823), Muted = Color(0x605954), Accent = Color(0x9E4428),
        Cream = Color(0xF5F1EB), Hairline = Color(0xDBD3CA);
    private static XBrush Color(int rgb) => new XSolidBrush(XColor.FromArgb(0xff000000u | (uint)rgb));

    private readonly Order order;
    private readonly ConfirmationDetails details;
    private readonly StoreContactOptions contact;
    private readonly PdfDocument document;
    private readonly Dictionary<(double, string), XFont> fonts = [];
    private readonly List<XImage> pictures = [];
    private readonly string placed, confirmed;
    private static string LocalDate(DateTime instant, string format) =>
        OrderTime.InSofia(instant.Kind == DateTimeKind.Local ? instant.ToUniversalTime() : instant).ToString(format, Bg);
    private PdfPage page = null!;
    private XGraphics canvas = null!;
    private int termsPage, withdrawalPage;

    static ConfirmationPdf() => GlobalFontSettings.FontResolver = new Fonts();

    internal static byte[] Create(Order order, ConfirmationDetails details, ConfirmationTerms? terms,
        StoreContactOptions contact, IReadOnlyDictionary<int, byte[]>? images)
    {
        using var form = Resource("WithdrawalFields.pdf");
        using var pdf = new ConfirmationPdf(order, details, contact, form);
        pdf.Summary(images);
        if (terms != null) pdf.Terms(terms);
        pdf.Withdrawal();
        pdf.FinishPages();
        using var stream = new MemoryStream();
        pdf.document.Save(stream, closeStream: false);
        return stream.ToArray();
    }

    private ConfirmationPdf(Order order, ConfirmationDetails details, StoreContactOptions contact, Stream form)
    {
        this.order = order;
        this.details = details;
        this.contact = contact;
        placed = order.CreatedAt == default ? "" : LocalDate(order.CreatedAt, "dd.MM.yyyy");
        confirmed = order.ConfirmedAtUtc is { } instant ? LocalDate(instant, "dd.MM.yyyy 'г. в' HH:mm") : "";
        document = PdfReader.Open(form, PdfDocumentOpenMode.Modify);
        document.Info.Title = $"Потвърждение на поръчка № {order.N} | Алгара";
        document.Info.Author = "Алгара дизайн ЕООД";
        document.Info.Creator = "Алгара";
        document.Info.Subject = "Потвърждение на поръчка";
        document.Info.CreationDate = DateTime.UtcNow;
    }

    public void Dispose()
    {
        canvas?.Dispose();
        foreach (var image in pictures) image.Dispose();
        document.Dispose();
    }

    private static Stream Resource(string path) => typeof(ConfirmationPdf).Assembly.GetManifestResourceStream(
        typeof(ConfirmationPdf), "Confirmation." + path) ?? throw new InvalidOperationException("Missing PDF resource " + path);

    private sealed class Fonts : IFontResolver
    {
        public FontResolverInfo ResolveTypeface(string familyName, bool bold, bool italic) =>
            new(familyName == "Noto Serif" ? "NotoSerif-Regular" : bold ? "NotoSans-Bold" : "NotoSans-Regular");

        public byte[] GetFont(string faceName)
        {
            using var source = Resource($"Fonts.{faceName}.ttf");
            using var bytes = new MemoryStream();
            source.CopyTo(bytes);
            return bytes.ToArray();
        }
    }

    private XFont Font(double size, string face = "")
    {
        if (!fonts.TryGetValue((size, face), out var font))
            fonts[(size, face)] = font = new XFont(face == "title" ? "Noto Serif" : "Noto Sans", size,
                face == "bold" ? XFontStyleEx.Bold : XFontStyleEx.Regular, new XPdfFontOptions(PdfFontEncoding.Unicode));
        return font;
    }

    private void DrawOn(PdfPage target)
    {
        canvas?.Dispose();
        page = target;
        canvas = XGraphics.FromPdfPage(page, XGraphicsPdfPageOptions.Append);
    }

    private void NewPage(string? bookmark = null)
    {
        // Preserve the template's page object and all of its AcroForm references at the end.
        var sheet = document.InsertPage(document.PageCount - 1);
        sheet.Size = PdfSharp.PageSize.A4;
        DrawOn(sheet);
        if (bookmark != null) document.Outlines.Add(bookmark, page);
    }

    private static string Euro(decimal amount) => amount.ToString("N2", Bg).Replace('\u00A0', ' ') + " €";
    private double Measure(string text, XFont font) => canvas.MeasureString(text, font).Width;
    private void Rule(double y, double x = Left, double end = Right) =>
        canvas.DrawLine(new XPen(((XSolidBrush)Hairline).Color, .65), x, y, end, y);

    private void Text(double x, double y, string value, XFont font, XBrush? color = null, bool right = false,
        double limit = Width, string? url = null)
    {
        if (string.IsNullOrEmpty(value)) return;
        var width = Measure(value, font);
        if (width > limit)
        {
            var size = Math.Max(1, Math.Floor(font.Size * limit * 10 / width) / 10);
            font = Font(size, font.Bold ? "bold" : "");
            width = Measure(value, font);
        }
        if (right) x -= width;
        canvas.DrawString(value, font, color ?? Ink, x, y);
        if (url != null)
            page.AddWebLink(LinkBox(x, y, width, font.Size), url);
    }

    private void Caption(double x, double y, string text, bool right = false, XBrush? color = null) =>
        Text(x, y, text.ToUpper(Bg), Font(8.7, "bold"), color ?? Accent, right);

    private PdfRectangle LinkBox(double x, double y, double width, double size) =>
        new(new XRect(x, page.Height.Point - y - 3, width, size + 3));

    // Wrap arbitrary saved names and specifications including uninterrupted SKUs.
    private IEnumerable<string> Wrap(string? text, XFont font, double width)
    {
        if (string.IsNullOrWhiteSpace(text)) yield break;
        foreach (var paragraph in text.ReplaceLineEndings("\n").Split('\n'))
        {
            var row = "";
            foreach (var word in paragraph.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
            {
                var proposed = row.Length == 0 ? word : row + " " + word;
                if (Measure(proposed, font) <= width) { row = proposed; continue; }
                if (row.Length != 0) yield return row;
                row = "";
                if (Measure(word, font) <= width) { row = word; continue; }
                foreach (var ch in word.EnumerateRunes())
                {
                    if (row.Length > 0 && Measure(row + ch, font) > width)
                    {
                        yield return row;
                        row = "";
                    }
                    row += ch;
                }
            }
            if (row.Length != 0) yield return row;
        }
    }
}
