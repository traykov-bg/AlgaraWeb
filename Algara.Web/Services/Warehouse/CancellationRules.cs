using System.Security.Cryptography;
using System.Text.Json;
using Algara.Data.Models;
using Algara.Web.ViewModels.Admin;

namespace Algara.Web.Services.Warehouse;

public static class CancellationRules
{
    public static string Hash(object values) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(values)));

    // Compare the issued rows, not their current catalogue entries. A duplicate may have a different number or date.
    public static bool SameSale(Invoice a, Invoice b) =>
        a.N != b.N && a.Standalone != null && b.Standalone != null &&
        a.Status == "Issued" && b.Status == "Issued" && a.CompanyN == b.CompanyN &&
        a.Direction == DocumentDirection.Outgoing && b.Direction == DocumentDirection.Outgoing &&
        a.InvoiceTypeN == InvoiceType.Sale && b.InvoiceTypeN == InvoiceType.Sale &&
        a.PartnerN == b.PartnerN && a.Standalone.RecipientN == b.Standalone.RecipientN &&
        a.TotalAmount == b.TotalAmount && a.NetAmount == b.NetAmount && a.VatAmount == b.VatAmount &&
        a.Items.Count != 0 && a.Items.Count == b.Items.Count &&
        a.Items.Select(LineKey).Order().SequenceEqual(b.Items.Select(LineKey).Order());

    private static string LineKey(InvoiceItem l) => Hash(new
    {
        l.LineType, l.ProductN, l.VariantN, l.Name, l.Specification, l.Sku, l.Unit, l.IsService,
        l.Quantity, l.UnitPrice, l.GrossUnitPrice, l.Discount, l.VatRate, l.NetAmount, l.VatAmount, l.TotalAmount
    });

    public static string? Check(CancellationForm form)
    {
        var input = form.Input;
        var note = form.Original.TypeN is InvoiceType.Credit or InvoiceType.Debit;
        if (input.SubmissionId == Guid.Empty || input.InvoiceN != form.Original.N)
            return "Отворете документа отново.";
        if (input.Kind == "amount")
            return "За последваща промяна на стойността използвайте кредитно или дебитно известие.";
        if (input.Kind is not ("duplicate" or "operator" or "client" or "data" or "text") || note != (input.Kind == "text"))
            return "Проверете избраната причина за анулиране.";
        if (string.IsNullOrWhiteSpace(input.Reason) || input.Reason.Length > 350)
            return "Опишете причината за анулиране до 350 знака.";
        if (input.Journal is not ("yes" or "no"))
            return "Уточнете с двете страни дали документът е отразен в ДДС дневник.";
        if (input.Kind == "operator")
        {
            if (form.External || form.Original.TypeN is not (InvoiceType.Sale or InvoiceType.Advance))
                return "Анулиране без замяна се допуска само за вътрешни фактури.";
            if (input.Journal == "yes")
                return "Фактурата е отразена в ДДС дневник. Проверете анулирането със счетоводството.";
            return form.OperatorProblem;
        }
        if (input.Kind == "duplicate")
        {
            if (input.Journal == "yes") return "Отразеният дубликат изисква проверка от счетоводството.";
            if (!form.Standalone || form.Receipts.Count != 0 || !input.Verified ||
                !form.Duplicates.Any(x => x.N == input.RetainedN))
                return "Потвърдете съвпадаща валидна фактура. Дубликатът трябва да е без плащане и предаване.";
            return null;
        }
        if (form.NextNumber == null) return "Проверете фирмената номерация на фактурите.";
        if (input.Kind == "text")
        {
            if (string.IsNullOrWhiteSpace(input.Grounds) || input.Grounds.Length > 250 ||
                input.Grounds.Trim() == form.Original.Grounds?.Trim())
                return "Въведете поправеното основание на известието до 250 знака.";
            return null;
        }
        if (form.Recipient is not { } target || !InvoiceIssuance.Registered(target))
            return "Изберете активна фирма с име, регистрационен номер и адрес.";
        var sameRegistration = string.Equals(target.RegistrationNumber?.Trim(),
            form.Original.Party.RegistrationNumber?.Trim(), StringComparison.OrdinalIgnoreCase);
        if (form.HasAdvance && (input.Kind == "client" || !sameRegistration))
            return "Получателят е обвързан с приспаднат аванс.";
        if (input.Kind == "client" && sameRegistration)
            return "Изберете друга фирма.";
        if (input.Kind == "data" && form.Original.Party == target)
            return "Данните в каталога съвпадат с оригинала. Проверете контрагента.";
        return null;
    }

    public static object Lines(Invoice invoice) => invoice.Items.OrderBy(l => l.N).Select(l => new
    {
        l.N, l.SourceInvoiceItemN, l.DocumentItemN, l.ReceiptDocumentN, Value = LineKey(l),
        Old = l.Details?.PreviousPrice, Price = l.Details?.NewPrice, Before = l.Details?.PreviousTotal, Credits = l.Details?.CreditNotes
    }).ToArray();
}
