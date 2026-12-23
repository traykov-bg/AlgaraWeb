using System.Security.Cryptography;
using System.Text.Json;
using Algara.Data.Models;
using Algara.Web.ViewModels.Admin;

namespace Algara.Web.Services.Warehouse;

public sealed record CreditNoteRequest(Guid SubmissionId, int CompanyN, int? DocumentN, long? RefundN, string Fingerprint);

public static class CreditNoteRules
{
    // Invoice amounts are positive. Previous notes and the result have the opposite sign.
    public sealed record Balance(decimal Net, decimal Vat, decimal Total)
    {
        public bool Valid => Net >= 0 && Vat >= 0 && Net + Vat == Total;
    }

    public static Balance? Calculate(decimal amount, Balance line, Balance invoice)
    {
        if (amount <= 0 || amount != decimal.Round(amount, 2) || !line.Valid || !invoice.Valid ||
            amount > line.Total || amount > invoice.Total) return null;

        // A series of rounded partial returns must consume exactly the original cents.
        // Never shift VAT from a different line to make an overdrawn invoice fit.
        var net = amount == line.Total ? line.Net :
            Math.Clamp(decimal.Round(amount / 1.20m, 2, MidpointRounding.AwayFromZero),
                Math.Max(0, amount - line.Vat), Math.Min(amount, line.Net));
        var vat = amount - net;
        return net <= invoice.Net && vat <= invoice.Vat ? new(-net, -vat, -amount) : null;
    }

    public static string Fingerprint(CreditNotePreview note) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(note)));

    public static Invoice Create(CreditNotePreview note, Guid submissionId, string number,
        string actorId, string actorName, DateTime now, Document? paired = null)
    {
        var link = new InvoiceCreditNote
        {
            SourceInvoiceN = note.SourceInvoiceN, SourceNumber = note.SourceNumber, SourceDate = note.SourceDate,
            OrderN = note.OrderN, DocumentN = note.DocumentN, Document = paired,
            DocumentNumber = paired?.Number ?? note.DocumentNumber, RefundN = note.RefundN,
            SourceInvoiceItemN = note.SourceInvoiceItemN, Reason = note.Reason,
            Name = note.Name, Specification = note.Specification, Unit = note.Unit,
            Quantity = note.Quantity, VatRate = note.VatRate
        };
        var invoice = new Invoice
        {
            CompanyN = note.CompanyN, PartnerN = note.PartnerN, InvoiceTypeN = InvoiceType.Credit,
            InvoiceNumberN = InvoiceNumber.Issued, Number = number, Direction = DocumentDirection.Outgoing,
            InvoiceDate = note.InvoiceDate, TaxDate = note.TaxDate, PayType = note.PayType, PaymentMethod = note.PaymentMethod,
            IssuerSnapshot = JsonSerializer.Serialize(note.Issuer), PartnerSnapshot = JsonSerializer.Serialize(note.Recipient),
            NetAmount = note.Net, VatAmount = note.Vat, TotalAmount = note.Total, CreditNote = link,
            SubmissionId = submissionId, ActorId = actorId, ActorName = actorName, CreatedAtUtc = now
        };
        invoice.History.Add(new InvoiceHistory
        {
            ActorId = actorId, ActorName = actorName, CreatedAtUtc = now, Action = "Issued",
            Details = JsonSerializer.Serialize(new { Number = number, submissionId, note.SourceInvoiceN, note.OrderN,
                note.DocumentN, link.DocumentNumber, note.RefundN, note.SourceInvoiceItemN, note.Reason, note.Total })
        });
        return invoice;
    }

    public static CreditNotePreview Read(Invoice i)
    {
        var c = i.CreditNote ?? throw new InvalidOperationException("Missing credit note source.");
        return new(i.CompanyN, i.PartnerN, JsonSerializer.Deserialize<InvoiceParty>(i.IssuerSnapshot)!,
            JsonSerializer.Deserialize<InvoiceParty>(i.PartnerSnapshot)!, c.OrderN, c.SourceInvoiceN,
            c.SourceNumber, c.SourceDate, c.DocumentN, c.DocumentNumber, c.SourceInvoiceItemN, c.RefundN,
            i.InvoiceDate, i.TaxDate, c.Reason, c.Name, c.Specification, c.Unit, c.Quantity, c.VatRate,
            i.NetAmount, i.VatAmount, i.TotalAmount, i.PayType, i.PaymentMethod, i.Number, i.ActorName);
    }
}
