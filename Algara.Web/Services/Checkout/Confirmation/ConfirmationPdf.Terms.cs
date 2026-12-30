using PdfSharp.Drawing;

namespace Algara.Web.Services.Checkout;

internal sealed partial class ConfirmationPdf
{
    private readonly List<(PdfSharp.Pdf.PdfPage Page, PdfSharp.Pdf.PdfRectangle Area)> formLinks = [];

    private void Terms(ConfirmationTerms terms)
    {
        termsPage = document.PageCount;
        foreach (var (first, last, bottom, title) in new[]
        {
            (0, 4, 766, "Общи условия"),
            (5, 6, 641, "Цени, плащане и доставка"),
            (7, 7, 689, "Право на отказ"),
            (8, 14, 711, "Гаранция, рекламации и спорове")
        })
        {
            void Start(string? heading)
            {
                NewPage(heading);
                Text(Left, 95, "Общи условия", Font(21, "title"));
                Text(Right, 93, terms.Date.ToString("d MMMM yyyy", Bg) + " г.", Font(9.5, "bold"), Muted, true);
            }
            if (first == 7) withdrawalPage = document.PageCount;
            Start(title);
            var sections = terms.Sections.Where(s => s.Number >= first && s.Number <= last).ToList();
            double size = 10.4;
            List<LegalRow> rows;
            while (true)
            {
                rows = LegalRows(sections, size);
                if (size <= 9.2 || rows.Sum(r => r.Step) <= bottom - 115) break;
                size = Math.Round(size - .2, 1);
            }
            var extra = Math.Clamp((bottom - 115 - rows.Sum(r => r.Step)) / rows.Count, 0, 2.8);
            var y = 124d;
            for (var i = 0; i < rows.Count; i++)
            {
                var row = rows[i];
                if (y + (row.Heading ? 27 : 0) > bottom) { Start(null); y = 124; }
                if (row.Heading)
                {
                    Caption(Left, y, row.Prefix);
                    Text(Left + 25, y, row.Text, Font(13.7, "title"));
                }
                else
                {
                    if (row.Prefix != "") Text(Left + 1, y, row.Prefix, Font(size - .4, "bold"), Accent);
                    if (row.Indented)
                        canvas.DrawLine(new XPen(((XSolidBrush)Accent).Color, 1.4), Left + 1, y - size, Left + 1,
                            i + 1 < rows.Count && rows[i + 1].Indented ? y + row.Step + extra - size : y + 2);
                    Text(Left + row.Indent, y, row.Text, Font(size));
                    const string label = "Откажете се от поръчката тук";
                    if (row.Text.StartsWith(label, StringComparison.Ordinal))
                    {
                        var x = Left + row.Indent;
                        var width = Measure(label, Font(size));
                        canvas.DrawLine(new XPen(((XSolidBrush)Accent).Color, .5), x, y + 1.6, x + width, y + 1.6);
                        formLinks.Add((page, LinkBox(x, y, width, size)));
                    }
                }
                y += row.Step + extra;
            }
            if (first == 5)
            {
                canvas.DrawRectangle(Cream, Left, 661, Width, 98);
                Caption(Left + 15, 684, $"За поръчка № {order.N}");
                Text(Left + 15, 707, "Остатък за плащане", Font(10), Muted);
                Text(Left + 15, 735, Euro(details.Balance), Font(15, "title"), limit: 208);
                Text(294, 707, details.DeliveryTitle, Font(10), Muted);
                Text(294, 735, details.Deadline, Font(14, "title"), limit: 249);
            }
            if (first == 7) formLinkPage = document.PageCount - 1;
            if (first == 8)
            {
                Rule(735);
                Text(Left, 756, "За рекламации", Font(10, "bold"));
                Email(Left + 106, 756, 250);
                Phone(Right, 756, true);
            }
        }
        foreach (var link in formLinks) link.Page.AddDocumentLink(link.Area, document.PageCount);
    }

    private sealed record LegalRow(string Text, double Step, double Indent, string Prefix,
        bool Heading = false, bool Indented = false);

    private List<LegalRow> LegalRows(List<ConfirmationSection> sections, double size)
    {
        var rows = new List<LegalRow>();
        var font = Font(size);
        void Space(double pad)
        {
            if (rows.Count != 0) rows[^1] = rows[^1] with { Step = rows[^1].Step + pad };
        }
        foreach (var section in sections)
        {
            if (section.Number > 0)
            {
                Space(7);
                rows.Add(new(section.Title, 20, 0, section.Number.ToString("00"), Heading: true));
            }
            int ordinal = 0;
            foreach (var block in section.Blocks)
            {
                var indent = block.Kind == "blockquote" || section.Number == 1 && ordinal == 0;
                var prefix = block.Kind == "li" ? section.Number == 4 ? $"{ordinal + 1}." : "•" : "";
                var offset = indent ? 13 : prefix.Length > 0 ? 17 : 0;
                foreach (var line in Wrap(block.Text, font, Width - offset))
                {
                    rows.Add(new(line, size * 1.32, offset, prefix, Indented: indent));
                    prefix = "";
                }
                Space(3.8);
                ordinal++;
            }
        }
        return rows;
    }
}
