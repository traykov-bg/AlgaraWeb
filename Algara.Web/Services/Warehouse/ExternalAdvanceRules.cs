using Algara.Data.Models;
using Algara.Web.Services.Payments;
using Algara.Web.ViewModels.Admin;

namespace Algara.Web.Services.Warehouse;

// Keep the selected payment, recipient and state of the sale bound to the reviewed page.
// The number and issue date come from the original, not from Algara's allocator.
public sealed record ExternalAdvanceRequest(Guid SubmissionId, int CompanyN, int RecipientN,
    AdvancePayment Payment, int? ReceiptN, DateOnly LatestDate, decimal SaleTotal, decimal OtherAdvances,
    string Fingerprint);

public static class ExternalAdvanceRules
{
    public static string? BlockReason(ExternalAdvancePage page)
    {
        if (page.Draft.Payment.PaidOn > page.LatestDate)
            return "Плащането е след датата на предаване. Проверете документа и плащането.";
        return InvoiceIssuance.BlockReason(page.Draft, registeringExternal: true);
    }

    public static ExternalAdvanceRequest Request(ExternalAdvancePage page, Guid submissionId) =>
        new(submissionId, page.Draft.CompanyN, page.Draft.RecipientN!.Value,
            page.Draft.Payment, page.ReceiptN, page.LatestDate, page.SaleTotal, page.OtherAdvances,
            InvoiceIssuance.Fingerprint(page.Draft));

    public static bool ValidNumber(string? number) =>
        number is { Length: 10 } && number != "0000000000" && number.All(char.IsAsciiDigit);

    public static long LastNumberAfterRegistration(long last, string number) =>
        Math.Max(last, long.Parse(number, System.Globalization.CultureInfo.InvariantCulture));

    public static string? Validate(ExternalAdvanceRequest request, string number, DateOnly invoiceDate, string? amount)
    {
        if (!ValidNumber(number))
            return "Въведете десетте цифри на номера от оригинала, включително водещите нули.";
        if (invoiceDate < request.Payment.PaidOn || invoiceDate > request.LatestDate)
            return $"Датата на фактурата трябва да е от {request.Payment.PaidOn:dd.MM.yyyy} до {request.LatestDate:dd.MM.yyyy} г.";
        var text = amount?.Trim();
        if (text == null || !System.Text.RegularExpressions.Regex.IsMatch(text, @"\A[0-9]{1,17}(?:[.,][0-9]{1,2})?\z") ||
            !PaymentService.Parse(text, out var value) || value != request.Payment.Amount || value <= 0)
            return $"Въведете цялата сума от {request.Payment.Amount:N2} € по плащане №{request.Payment.N}.";
        return null;
    }

    public static Invoice Create(ExternalAdvancePage page, Guid submissionId, string number,
        DateOnly date, PreparedPrivateDocument original, string actorId, string actorName, DateTime now)
    {
        var invoice = InvoiceIssuance.Create(page.Draft, submissionId, number, actorId, actorName, now);
        invoice.InvoiceDate = date;
        invoice.Advance!.ExternalFile = new ExternalAdvanceFile
        {
            FileName = $"Аванс-{number}{original.Extension}",
            Contents = original.Contents
        };
        var audit = invoice.History.Single();
        audit.Action = "RegisteredExternal";
        audit.Details = System.Text.Json.JsonSerializer.Serialize(new
        {
            invoice.Number, invoice.InvoiceDate, page.Draft.Payment, page.ReceiptN,
            invoice.Advance.ExternalFile.FileName, submissionId,
            PreviousLastNumber = page.Draft.LastNumber,
            LastNumber = LastNumberAfterRegistration(page.Draft.LastNumber!.Value, number)
        });
        return invoice;
    }
}
