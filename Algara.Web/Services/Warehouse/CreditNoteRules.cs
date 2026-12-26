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

    // Keep the cents assigned at issue. A refund or an advance on one order cannot
    // consume the balance of a different receipt, even for an identical product.
    public static Balance ReceiptBalance(Invoice source, int receiptN,
        IEnumerable<(int? ItemN, Balance Amount)> prior)
    {
        var lines = source.Items.Where(l => l.ReceiptDocumentN == receiptN).ToArray();
        var ids = lines.Select(l => l.N).ToHashSet();
        var notes = prior.Where(c => c.ItemN.HasValue && ids.Contains(c.ItemN.Value)).Select(c => c.Amount).ToArray();
        var deductions = source.Deductions.Where(d => d.ReceiptDocumentN == receiptN)
            .Select(InvoiceIssuance.ReadDeduction).ToArray();
        return new(lines.Sum(l => l.NetAmount) - deductions.Sum(d => d.RemainingNet) + notes.Sum(n => n.Net),
            lines.Sum(l => l.VatAmount) - deductions.Sum(d => d.RemainingVat) + notes.Sum(n => n.Vat),
            lines.Sum(l => l.TotalAmount) - deductions.Sum(d => d.RemainingTotal) + notes.Sum(n => n.Total));
    }

    public static Balance? Calculate(decimal amount, Balance line, Balance invoice, Balance? receipt = null)
    {
        if (amount <= 0 || amount != decimal.Round(amount, 2) || !line.Valid || !invoice.Valid ||
            amount > line.Total || amount > invoice.Total) return null;

        // A series of rounded partial returns must consume exactly the original cents.
        // Never shift VAT from a different line to make an overdrawn invoice fit.
        // A deducted advance can leave less than a full line. When closing this receipt
        // keep its assigned cents, provided both components still fit the selected line.
        var net = amount == line.Total ? line.Net : receipt != null && amount == receipt.Total ? receipt.Net :
            Math.Clamp(decimal.Round(amount / 1.20m, 2, MidpointRounding.AwayFromZero),
                Math.Max(0, amount - line.Vat), Math.Min(amount, line.Net));
        var vat = amount - net;
        if (net > line.Net || vat > line.Vat) return null;
        if (receipt != null && (!receipt.Valid || net > receipt.Net || vat > receipt.Vat)) return null;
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
