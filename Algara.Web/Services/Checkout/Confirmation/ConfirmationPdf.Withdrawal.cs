using PdfSharp.Drawing;

namespace Algara.Web.Services.Checkout;

internal sealed partial class ConfirmationPdf
{
    private int formLinkPage;

    private void Withdrawal()
    {
        DrawOn(document.Pages[document.PageCount - 1]);
        document.Outlines.Add("Формуляр за отказ", page);
        Text(Left, 102, "Формуляр за отказ", Font(25, "title"));
        Text(Left, 129, "Попълнете и изпратете тази страница само ако желаете да се откажете от покупката.", Font(10.2, "bold"));
        Text(Left, 148, "Можете да подадете отказ и през сайта чрез „Откажете се от поръчката тук“.", Font(10.2));
        canvas.DrawRectangle(Cream, Left, 169, Width, 73);
        Text(Left + 14, 191, "До „Алгара дизайн“ ЕООД", Font(11, "bold"));
        Text(Left + 14, 211, "гр. Брезово, ул. „Георги Димитров“ № 58, България", Font(10));
        Email(Left + 14, 228, 469);
        var date = placed == "" ? "" : $" от {placed} г.";
        Text(Left, 273, $"Уведомявам Ви, че се отказвам от посочените по-долу стоки от поръчка № {order.N}{date}", Font(10.2));
        Text(Left, 293, "За отказ от всички стоки напишете „Цялата поръчка“ в полето по-долу.", Font(9.8), Muted);
        Caption(Left, 324, "Стоки и количества", color: Muted);
        Rule(407);
        Caption(Left, 441, "Дата на получаване", color: Muted);
        Caption(311, 441, "Дата на изявлението", color: Muted);
        Rule(481, Left, Left + 239);
        Rule(481, 311);
        Caption(Left, 514, "Име и фамилия", color: Muted);
        Rule(554);
        Caption(Left, 589, "Адрес на потребителя", color: Muted);
        Rule(644);
        Caption(Left, 677, "Подпис при подаване на хартия", color: Muted);
        Rule(716, Left, Left + 247);
        Text(Left, 745, "Изпратете попълнения формуляр по имейл или по пощата и запазете копие за себе си.", Font(9.4), Muted);
        if (withdrawalPage > 0)
        {
            Text(Left, 764, $"За връщането на стоките вижте стр. {withdrawalPage}.", Font(9.4, "bold"), Accent);
            page.AddDocumentLink(LinkBox(Left, 764, 238, 12), withdrawalPage);
        }
    }

    private void Email(double x, double y, double width, bool footer = false) =>
        Text(x, y, contact.PublicEmail, Font(footer ? 8.3 : 10, "bold"), Accent,
            limit: width, url: "mailto:" + contact.PublicEmail);

    private void Phone(double x, double y, bool right = false, bool footer = false)
    {
        if (contact.DialNumber is not { } dial) return;
        if (dial.StartsWith("08") && dial.Length == 10) dial = "+359" + dial[1..];
        Text(x, y, contact.Phone!, Font(footer ? 8.3 : 10, "bold"), footer ? Muted : Accent, right, 91, "tel:" + dial);
    }

    // Add page references only after all item rows and legal chapters have flowed.
    private void FinishPages()
    {
        for (int i = 1; i <= document.PageCount; i++)
        {
            DrawOn(document.Pages[i - 1]);
            Text(Left, 44, "А Л Г А Р А", Font(17.5, "bold"), Accent);
            if (details.IsTest) Caption(Right, 29, "Тестова куриерска калкулация", true);
            var date = order.ConfirmedAtUtc is { } time ? LocalDate(time, "dd.MM.yyyy") : placed;
            Text(Right, 46, $"Поръчка № {order.N}" + (date == "" ? "" : "   /   " + date + " г."), Font(9.1), Muted, true);
            Rule(60);
            Rule(788);
            Text(Left, 806, "„Алгара дизайн“ ЕООД", Font(8.7, "bold"));
            Text(Left, 821, "ЕИК 208361442   ·   ДДС № BG208361442", Font(8.2), Muted);
            Email(287, 806, 206, true);
            Phone(287, 821, footer: true);
            Text(Right, 813, $"{i}   /   {document.PageCount}", Font(9, "bold"), Muted, true);
            if (i == contentsPage)
            {
                Caption(294, contentsY + 24, "В този документ");
                var y = contentsY + 46;
                void Entry(string label, int target)
                {
                    if (target == 0) return;
                    Text(294, y, label, Font(9.8, "bold"));
                    Text(Right, y, "стр. " + target, Font(9.4, "bold"), Accent, true);
                    page.AddDocumentLink(LinkBox(294, y, Right - 294, 12), target);
                    y += 21;
                }
                Entry("Общи условия", termsPage);
                Entry("Право на отказ и връщане", withdrawalPage);
                Entry("Формуляр за отказ", document.PageCount);
            }
            if (i == formLinkPage)
            {
                canvas.DrawRectangle(Cream, Left, 713, Width, 50);
                Text(Left + 14, 743, "Формуляр за отказ", Font(11, "bold"), Accent);
                Text(Right - 14, 743, "Към стр. " + document.PageCount, Font(10, "bold"), Accent, true);
                page.AddDocumentLink(LinkBox(Left, 760, Width, 47), document.PageCount);
            }
        }
        canvas.Dispose();
        canvas = null!;
    }
}
