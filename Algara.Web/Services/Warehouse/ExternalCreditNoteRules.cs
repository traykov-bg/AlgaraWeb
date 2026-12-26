using System.Security.Cryptography;
using System.Text.Json;
using Algara.Data.Models;
using Algara.Web.ViewModels.Admin;

namespace Algara.Web.Services.Warehouse;

public sealed record ExternalCreditNoteInput(string Number, DateOnly Date, decimal Amount, string Reason);

public static class ExternalCreditNoteRules
{
    // Review the same correction as for internal issue, including the other notes and remaining balance.
    // Unrelated changes to the common series do not invalidate the review. Recheck it under lock.
    public static CreditNoteRequest Request(ExternalCreditNotePage page, Guid id)
    {
        var note = page.Note;
        var values = new
        {
            page.Note, page.SourceTotal, page.SourceExternal, page.SaleN, page.SaleNumber,
            page.PaymentN, page.OrderTotal, page.Paid, page.ToInvoice, page.OtherNotes,
            page.ReceiptTotal, page.ReceiptAfterCredit, page.DebitedAmount
        };
        var fingerprint = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(values)));
        return new(id, note.CompanyN, note.DocumentN, note.RefundN, fingerprint);
    }

    public static string? Validate(ExternalCreditNotePage page, ExternalCreditNoteInput input)
    {
        var note = page.Note;
        if (note.DocumentN.HasValue == note.RefundN.HasValue || note.Total >= 0 ||
            page.DebitedAmount < 0 || note.RefundN.HasValue && page.DebitedAmount != 0 ||
            page.SourceTotal + page.DebitedAmount + page.OtherNotes.Sum(n => n.Total) + note.Total < 0 ||
            page.ReceiptAfterCredit < 0)
            return "Проверете корекцията и остатъка по първоначалната фактура.";
        if (!ExternalAdvanceRules.ValidNumber(input.Number))
            return "Въведете десетте цифри от номера на оригинала, включително водещите нули.";
        var earliest = note.SourceDate > note.TaxDate ? note.SourceDate : note.TaxDate;
        if (input.Date < earliest || input.Date > note.InvoiceDate)
            return $"Датата на известието трябва да е от {earliest:dd.MM.yyyy} до {note.InvoiceDate:dd.MM.yyyy} г.";
        if (string.IsNullOrWhiteSpace(input.Reason) || input.Reason.Length > 500)
            return "Въведете основанието от оригиналното известие до 500 знака.";
        if (input.Amount != -note.Total)
            return $"Въведете цялото намаление с ДДС от {-note.Total:N2} € без знак минус.";
        return null;
    }

    public static Invoice Create(ExternalCreditNotePage page, ExternalCreditNoteInput input, Guid submissionId,
        PreparedPrivateDocument original, string actorId, string actorName, DateTime now)
    {
        var note = page.Note with { InvoiceDate = input.Date, Reason = input.Reason };
        var invoice = CreditNoteRules.Create(note, submissionId, input.Number, actorId, actorName, now);
        var link = invoice.Details!;
        link.CreditFile = new ExternalCreditNoteFile
        {
            FileName = $"Кредитно-известие-{input.Number}{original.Extension}", Contents = original.Contents
        };
        var entry = invoice.History.Single();
        entry.Action = "ExternalCreditNoteRegistered";
        entry.Details = JsonSerializer.Serialize(new
        {
            invoice.Number, invoice.InvoiceDate, invoice.TaxDate, invoice.TotalAmount, invoice.NetAmount, invoice.VatAmount,
            link.SourceInvoiceN, link.SourceNumber, link.SourceDate, note.SourceInvoiceItemN, link.OrderN,
            link.DocumentN, link.DocumentNumber, note.RefundN, page.PaymentN, link.Reason,
            link.CreditFile.FileName, submissionId, PreviousLastNumber = page.LastNumber,
            LastNumber = ExternalAdvanceRules.LastNumberAfterRegistration(page.LastNumber, input.Number)
        });
        return invoice;
    }

    public static bool Matches(Invoice invoice, CreditNoteRequest request, ExternalCreditNoteInput input,
        PreparedPrivateDocument file, string actorId) =>
        invoice.SubmissionId == request.SubmissionId && invoice.CompanyN == request.CompanyN &&
        invoice.ActorId == actorId && invoice.Number == input.Number && invoice.InvoiceDate == input.Date &&
        invoice.TotalAmount == -input.Amount && invoice.Details is { InvoiceTypeN: InvoiceType.Credit, CreditFile: { } saved } note &&
        note.DocumentN == request.DocumentN && note.PaymentN == request.RefundN && note.Reason == input.Reason &&
        Path.GetExtension(saved.FileName) == file.Extension && saved.Contents.AsSpan().SequenceEqual(file.Contents);
}
