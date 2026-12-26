using System.Security.Cryptography;
using System.Text.Json;
using Algara.Data.Models;
using Algara.Web.ViewModels.Admin;

namespace Algara.Web.Services.Warehouse;

public sealed record CreditNoteRequest(Guid SubmissionId, int CompanyN, int? DocumentN, long? RefundN, string Fingerprint);

public static class CreditNoteRules
{
    // Invoices and debit notes are positive. Previous credits and the result are negative.
    public sealed record Balance(decimal Net, decimal Vat, decimal Total)
    {
        public bool Valid => Net >= 0 && Vat >= 0 && Net + Vat == Total;

        public Balance Apply(IEnumerable<Balance> changes) => changes.Aggregate(this,
            (b, change) => new(b.Net + change.Net, b.Vat + change.Vat, b.Total + change.Total));
    }

    public sealed record Increase(int? ReceiptN, int? ItemN, Balance Amount);

    // All issued increases affect the invoice. An extra service belongs to its own
    // receipt, but must never increase the amount refundable for a different line.
    public static Balance? CalculateForSource(decimal amount, Invoice source, InvoiceReceipt? receipt, InvoiceItem? item,
        IReadOnlyList<(int? ItemN, Balance Amount)> prior, IReadOnlyList<Increase> increases)
    {
        var remaining = new Balance(source.NetAmount, source.VatAmount, source.TotalAmount)
            .Apply(prior.Select(c => c.Amount)).Apply(increases.Select(d => d.Amount));
        if (item == null)
            return receipt == null && increases.Count == 0 ? Calculate(amount, remaining, remaining) : null;
        if (receipt == null || receipt.DocumentDate != null && item.ReceiptDocumentN != receipt.DocumentN) return null;
        var selected = increases.Where(d => d.ReceiptN == receipt.DocumentN).ToArray();
        var line = new Balance(item.NetAmount, item.VatAmount, item.TotalAmount)
            .Apply(prior.Where(c => c.ItemN == item.N).Select(c => c.Amount))
            .Apply(selected.Where(d => d.ItemN == item.N).Select(d => d.Amount));
        var part = receipt.DocumentDate == null ? remaining : ReceiptBalance(source, receipt.DocumentN, prior)
            .Apply(selected.Select(d => d.Amount));
        return Calculate(amount, line, remaining, part);
    }

    // Keep the cents assigned at issue. A refund or an advance on one order cannot
    // consume the balance of a different receipt, even for an identical product.
    public static Balance ReceiptBalance(Invoice source, int receiptN,
        IEnumerable<(int? ItemN, Balance Amount)> prior)
    {
        var lines = source.Items.Where(l => l.ReceiptDocumentN == receiptN).ToArray();
        var ids = lines.Select(l => l.N).ToHashSet();
        var notes = prior.Where(c => c.ItemN.HasValue && ids.Contains(c.ItemN.Value)).Select(c => c.Amount).ToArray();
        // Advance deductions are signed lines of the same receipt.
        return new(lines.Sum(l => l.NetAmount) + notes.Sum(n => n.Net),
            lines.Sum(l => l.VatAmount) + notes.Sum(n => n.Vat),
            lines.Sum(l => l.TotalAmount) + notes.Sum(n => n.Total));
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
        var link = new InvoiceDetail
        {
            CompanyN = note.CompanyN, InvoiceTypeN = InvoiceType.Credit,
            SourceInvoiceN = note.SourceInvoiceN, SourceNumber = note.SourceNumber, SourceDate = note.SourceDate,
            OrderN = note.OrderN, DocumentN = note.DocumentN, Document = paired,
            DocumentNumber = paired?.Number ?? note.DocumentNumber, PaymentN = note.RefundN, Reason = note.Reason
        };
        var line = new InvoiceItem
        {
            LineType = InvoiceLineType.Credit,
            SourceInvoiceItemN = note.RefundN.HasValue ? note.AdvanceItemN : note.SourceInvoiceItemN,
            Name = note.Name, Specification = note.Specification, Unit = note.Unit, ProductN = note.ProductN,
            VariantN = note.VariantN, Sku = note.Sku, IsService = note.IsService || note.RefundN.HasValue,
            Quantity = note.Quantity, VatRate = note.VatRate, NetAmount = note.Net,
            UnitPrice = decimal.Round(note.Net / Math.Max(1, note.Quantity), 6, MidpointRounding.AwayFromZero),
            VatAmount = note.Vat, TotalAmount = note.Total
        };
        var invoice = new Invoice
        {
            CompanyN = note.CompanyN, PartnerN = note.PartnerN, InvoiceTypeN = InvoiceType.Credit,
            InvoiceNumberN = InvoiceNumber.Issued, Number = number, Direction = DocumentDirection.Outgoing,
            InvoiceDate = note.InvoiceDate, TaxDate = note.TaxDate, PayType = note.PayType, PaymentMethod = note.PaymentMethod,
            IssuerSnapshot = JsonSerializer.Serialize(note.Issuer), PartnerSnapshot = JsonSerializer.Serialize(note.Recipient),
            NetAmount = note.Net, VatAmount = note.Vat, TotalAmount = note.Total, Details = link, Items = [line],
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
        var c = i.Details ?? throw new InvalidOperationException("Missing credit note source.");
        var line = i.Items.Single(l => l.LineType == InvoiceLineType.Credit);
        return new(i.CompanyN, i.PartnerN, JsonSerializer.Deserialize<InvoiceParty>(i.IssuerSnapshot)!,
            JsonSerializer.Deserialize<InvoiceParty>(i.PartnerSnapshot)!, c.OrderN!.Value, c.SourceInvoiceN!.Value,
            c.SourceNumber!, c.SourceDate!.Value, c.DocumentN, c.DocumentNumber,
            c.PaymentN.HasValue ? null : line.SourceInvoiceItemN, c.PaymentN,
            i.InvoiceDate, i.TaxDate, c.Reason!, line.Name, line.Specification, line.Unit, line.Quantity, line.VatRate,
            line.NetAmount, line.VatAmount, line.TotalAmount, i.PayType, i.PaymentMethod, i.Number, i.ActorName)
        {
            ProductN = line.ProductN, VariantN = line.VariantN, Sku = line.Sku, IsService = line.IsService,
            AdvanceItemN = c.PaymentN.HasValue ? line.SourceInvoiceItemN : null
        };
    }
}
