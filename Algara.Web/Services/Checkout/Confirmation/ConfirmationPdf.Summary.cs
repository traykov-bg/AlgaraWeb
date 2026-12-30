using PdfSharp.Drawing;

namespace Algara.Web.Services.Checkout;

internal sealed partial class ConfirmationPdf
{
    private int contentsPage;
    private double contentsY;

    private void Summary(IReadOnlyDictionary<int, byte[]>? images)
    {
        NewPage("Потвърждение на поръчката");
        Caption(Left, 88, $"Поръчка № {order.N}");
        if (confirmed != "") Text(Right, 88, "Потвърдена на " + confirmed + " ч.", Font(9.7, "bold"), Muted, true);
        Text(Left, 128, "Поръчката Ви е потвърдена", Font(25, "title"));
        Text(Left, 154, "Благодарим Ви за поръчката! Запазете този документ заедно с данните за плащането.", Font(10.3));
        var y = DeliveryPanel();
        if (details.Lines.Length > 0) y = Table(y);
        for (var index = 0; index < details.Lines.Length; index++)
        {
            var line = details.Lines[index];
            var title = Font(10.8, "bold");
            var description = Font(9.4);
            var name = Wrap(line.Name, title, 223).ToList();
            var spec = Wrap(line.Detail, description, 223).ToList();
            var extended = spec.Count > 6;
            if (extended) spec = Wrap(line.Detail, description, Width - 62).ToList();
            var height = Math.Max(65, 24 + name.Count * 15 + spec.Count * 13);
            if (y + Math.Min(height, 610) > 745) { NewPage(); y = Table(85); }

            if (images?.TryGetValue(line.ItemNumber, out var jpeg) == true)
            {
                var image = XImage.FromStream(new MemoryStream(jpeg, 0, jpeg.Length, writable: false, publiclyVisible: true));
                pictures.Add(image);
                var scale = Math.Min(54d / image.PixelWidth, 48d / image.PixelHeight);
                double w = image.PixelWidth * scale, h = image.PixelHeight * scale;
                canvas.DrawImage(image, Left + (54 - w) / 2, y + (65 - h) / 2, w, h);
            }
            else
            {
                canvas.DrawRectangle(Cream, Left, y + 13, 45, 37);
                Text(Left + 9, y + 37, (index + 1).ToString("00"), Font(14, "title"), Accent);
            }
            Text(358, y + 33, line.Quantity.ToString(), Font(10), right: true, limit: 34);
            Text(453, y + 33, Euro(line.UnitPrice), Font(10), right: true, limit: 87);
            Text(Right, y + 33, Euro(line.Quantity * line.UnitPrice), Font(10, "bold"), right: true, limit: 96);
            var start = y;
            y += 22;
            foreach (var row in name)
            {
                Text(Left + 61, y, row, title);
                y += 15;
            }
            if (extended) y = Math.Max(y, start + 56);
            foreach (var row in spec)
            {
                if (y > 740)
                {
                    NewPage();
                    Caption(Left, 85, $"Артикул {index + 1} · продължение");
                    start = 95;
                    y = 112;
                }
                Text(Left + 61, y, row, description, Muted);
                y += 13;
            }
            y = Math.Max(start + 65, y + 5);
            Rule(y);
        }
        SummaryEnd(y + 26);
    }

    private double DeliveryPanel()
    {
        var name = Wrap(order.ContactName, Font(10.8, "bold"), 221).ToList();
        var address = Wrap(details.Destination, Font(9.7), 221).ToList();
        var height = Math.Max(89, 49 + name.Count * 15 + address.Count * 13);
        canvas.DrawRectangle(Cream, Left, 175, Width, height);
        Caption(Left + 15, 197, details.DeliveryTitle);
        Text(Left + 15, 222, details.Deadline, Font(14, "title"), limit: 232);
        Text(Left + 15, 245, details.DeliveryCost, Font(10), Muted, limit: 232);
        canvas.DrawLine(new XPen(((XSolidBrush)Hairline).Color, .7), 298, 190, 298, 160 + height);
        Caption(314, 197, "Получател");
        var y = 217;
        foreach (var row in name) { Text(314, y, row, Font(10.8, "bold")); y += 15; }
        foreach (var row in address) { Text(314, y + 3, row, Font(9.7)); y += 13; }
        return 175 + height + 27;
    }

    private double Table(double y)
    {
        Caption(Left, y, "Артикул", color: Muted);
        Caption(358, y, "Брой", true, Muted);
        Caption(453, y, "Ед. цена", true, Muted);
        Caption(Right, y, "Сума", true, Muted);
        Rule(y + 10);
        return y + 10;
    }

    private void SummaryEnd(double y)
    {
        var totalHeight = details.Totals.Length * 21 + 51;
        var steps = details.NextSteps.Select(p => Wrap(p, Font(9.6), 221).ToList()).ToArray();
        var goods = details.Lines.Where(i => !i.IsService).ToList();
        var names = goods.Select(item => Wrap(item.Name, Font(9.6, "bold"), 169).ToList()).ToList();
        var rows = steps.Sum(s => s.Count) + names.Sum(n => n.Count);
        var estimate = Math.Max(totalHeight, 34 + rows * 13 + steps.Length * 5);
        if (y + totalHeight > 748 || (y + estimate > 755 && estimate < 520))
        {
            NewPage();
            y = 90;
        }
        var end = y + totalHeight;
        var ty = y;
        foreach (var total in details.Totals)
        {
            var f = Font(10, total.Label == "Общо с ДДС" ? "bold" : "");
            Text(296, ty, total.Label, f, limit: 141);
            Text(Right, ty, Euro(total.Amount), f, right: true, limit: 112);
            ty += 21;
        }
        canvas.DrawRectangle(Cream, 283, ty - 5, Right - 283, 48);
        Text(296, ty + 25, details.Balance > 0 ? "За доплащане" : "Остатък", Font(10.6, "bold"), Accent);
        Text(Right - 12, ty + 26, Euro(details.Balance), Font(18, "title"), Accent, true, 146);
        Caption(Left, y, "Какво следва");
        y += 19;
        if (names.Count != 0)
        {
            Text(Left, y, "Ще получите", Font(9.8));
            y += 15;
        }
        void Continue()
        {
            if (y <= 752) return;
            NewPage();
            Caption(Left, 85, "Какво следва");
            y = 108;
            end = 0;
        }
        for (int i = 0; i < names.Count; i++)
        {
            Continue();
            var wide = y >= end + 16;
            var rowsForItem = wide ? Wrap(goods[i].Name, Font(9.6, "bold"), Width - 52).ToList() : names[i];
            if (y + (rowsForItem.Count - 1) * 13 > 752)
            {
                y = 753;
                Continue();
                wide = true;
                rowsForItem = Wrap(goods[i].Name, Font(9.6, "bold"), Width - 52).ToList();
            }
            Text(wide ? Right : Left + 218, y, $"{goods[i].Quantity} бр.", Font(9.5), Muted, true, 47);
            foreach (var name in rowsForItem)
            {
                Continue();
                Text(Left, y, name, Font(9.6, "bold"));
                y += 13;
            }
        }
        for (int i = 0; i < steps.Length; i++)
        {
            y += 5;
            // Long agreed specifications can flow across the full width below the totals.
            var lines = steps[i];
            if (lines.Count > 10)
            {
                y = Math.Max(y, end + 14);
                lines = Wrap(details.NextSteps[i], Font(9.6), Width).ToList();
            }
            foreach (var row in lines)
            {
                Continue();
                Text(Left, y, row, Font(9.6));
                y += 13;
            }
        }
        y = Math.Max(y, end) + 10;
        if (y > 639) { NewPage(); y = 85; }
        contentsPage = document.PageCount - 1;
        contentsY = y;
        Rule(y);
        Caption(Left, y + 24, "При въпроси");
        Phone(Left, y + 46);
        Email(Left + 94, y + 46, 147);
        Text(Left, y + 67, $"Понеделник до петък, {contact.Hours} ч.", Font(9.1), limit: 242);
        Text(Left, y + 85, "Магазин в Пловдив, бул. „Освобождение“ 39", Font(9.1), limit: 242);
        Text(Left, y + 121, (placed == "" ? "" : $"Подадена на {placed} г.   ·   ") +
            "Цените са в евро с ДДС.   ·   Този документ не е фактура.", Font(9), Muted);
    }
}
