using System.Security.Cryptography;
using System.Text.Json;
using Algara.Data.Models;
using Algara.Web.Services.Payments;
using Algara.Web.ViewModels.Admin;

namespace Algara.Web.Services.Warehouse;

public static class DebitNoteRules
{
    // Use the entire remaining gross amount, not a rounded unit price after a value-only credit.
    public static (List<DebitRow> Rows, string? Error) Calculate(IReadOnlyList<DebitSourceLine> available,
        IReadOnlyList<DebitLineInput> input, decimal current)
    {
        if (input.Count is < 1 or > 100)
            return ([], "Изберете ред за увеличение или добавете услуга. Допустими са до 100 реда.");
        var items = available.ToDictionary(l => l.N);
        var rows = new List<DebitRow>();
        foreach (var line in input)
        {
            if (line.Price is not decimal price || price is <= 0 or > 9999999.99m || decimal.Round(price, 2) != price)
                return ([], "Въведете положителна цена с до два знака след запетаята.");
            if (line.SourceInvoiceItemN is int n)
            {
                if (!items.Remove(n, out var item) || item.Quantity is < 1 or > 9999 || item.Amount < 0 ||
                    !string.IsNullOrWhiteSpace(line.Name))
                    return ([], "Проверете избраните редове. Всеки ред с оставащи бройки се избира веднъж.");
                var total = price * item.Quantity - item.Amount;
                if (total <= 0m)
                    return ([], $"Въведете по-висока цена за „{item.Name}“.");
                rows.Add(new(n, item.Name, item.Specification, item.Unit, item.IsService, item.Quantity,
                    decimal.Round(item.Amount / item.Quantity, 6, MidpointRounding.AwayFromZero), price, 0, 0, total)
                {
                    ProductN = item.ProductN, VariantN = item.VariantN, Sku = item.Sku
                });
            }
            else
            {
                if (line.Name?.Trim() is not { Length: > 0 and <= 150 } name || name.Any(char.IsControl))
                    return ([], "Опишете всяка допълнителна услуга с до 150 знака на един ред.");
                rows.Add(new(null, name, null, "бр.", true, 1, 0, price, 0, 0, price));
            }
        }
        var totals = WarehouseValuation.Calculate(rows.Select(l => new DocumentItem
        {
            UnitPrice = l.Total, Quantity = 1, VatRate = 20m, UnitPriceIncludesVat = true
        }).ToArray());
        if (current < 0 || !PaymentRules.Money(current + totals.Total))
            return ([], "Стойността след увеличението е извън допустимия диапазон.");
        return (rows.Select((r, i) => r with
        {
            Net = totals.NetByLine[i], Vat = r.Total - totals.NetByLine[i]
        }).ToList(), null);
    }

    public static string Fingerprint(DebitNoteForm form) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            form.Preview, form.Selected, form.Lines, form.Debits, form.SourceTotal, form.IsExternal
        })));

    public static Invoice Create(DebitNotePreview note, Guid submissionId, string number,
        string actorId, string actorName, DateTime now, string fingerprint)
    {
        var link = new InvoiceDetail
        {
            CompanyN = note.CompanyN, InvoiceTypeN = InvoiceType.Debit,
            SourceInvoiceN = note.SourceInvoiceN, SourceNumber = note.SourceNumber,
            SourceDate = note.SourceDate, DocumentN = note.ReceiptN, DocumentNumber = note.ReceiptNumber,
            OrderN = note.OrderN, Reason = note.Reason, DueBefore = note.DueBefore
        };
        var invoice = new Invoice
        {
            CompanyN = note.CompanyN, PartnerN = note.PartnerN, InvoiceTypeN = InvoiceType.Debit,
            InvoiceNumberN = InvoiceNumber.Issued, Number = number, Direction = DocumentDirection.Outgoing,
            InvoiceDate = note.InvoiceDate, TaxDate = note.TaxDate, PayType = note.MethodN, PaymentMethod = note.PaymentMethod,
            IssuerSnapshot = JsonSerializer.Serialize(note.Issuer), PartnerSnapshot = JsonSerializer.Serialize(note.Recipient),
            NetAmount = note.Net, VatAmount = note.Vat, TotalAmount = note.Total, Details = link,
            Items = note.Lines.Select(l => new InvoiceItem
            {
                LineType = l.SourceInvoiceItemN.HasValue ? InvoiceLineType.Debit : InvoiceLineType.AdditionalService,
                SourceInvoiceItemN = l.SourceInvoiceItemN, Name = l.Name, Specification = l.Specification,
                ProductN = l.ProductN, VariantN = l.VariantN, Sku = l.Sku, IsService = l.IsService,
                Unit = l.Unit, Quantity = l.Quantity, VatRate = 20m,
                UnitPrice = decimal.Round(l.Net / l.Quantity, 6, MidpointRounding.AwayFromZero),
                NetAmount = l.Net, VatAmount = l.Vat, TotalAmount = l.Total,
                Details = l.SourceInvoiceItemN.HasValue ? new InvoiceItemDetail
                {
                    NewPrice = l.Price, PreviousPrice = l.PreviousPrice, PreviousTotal = l.Price * l.Quantity - l.Total
                } : null
            }).ToList(),
            ActorId = actorId, ActorName = actorName, CreatedAtUtc = now, SubmissionId = submissionId
        };
        invoice.History.Add(new InvoiceHistory
        {
            Action = "DebitNoteIssued", ActorId = actorId, ActorName = actorName, CreatedAtUtc = now,
            Details = JsonSerializer.Serialize(new { Fingerprint = fingerprint, Number = number,
                note.SourceInvoiceN, note.SourceNumber, note.ReceiptN, note.OrderN, note.Total, note.Reason, submissionId })
        });
        return invoice;
    }

    public static DebitNotePreview Read(Invoice i)
    {
        var d = i.Details ?? throw new InvalidOperationException("Missing debit note source.");
        return new(i.CompanyN, i.PartnerN, JsonSerializer.Deserialize<InvoiceParty>(i.IssuerSnapshot)!,
            JsonSerializer.Deserialize<InvoiceParty>(i.PartnerSnapshot)!, d.SourceInvoiceN!.Value, d.SourceNumber!,
            d.SourceDate!.Value, d.DocumentN, d.DocumentNumber, d.OrderN, i.InvoiceDate, i.TaxDate, d.Reason!,
            i.PayType!.Value, i.PaymentMethod!, i.Items.OrderBy(l => l.N).Select(l => new DebitRow(l.SourceInvoiceItemN,
                l.Name, l.Specification, l.Unit, l.IsService, l.Quantity,
                l.LineType == InvoiceLineType.AdditionalService ? 0m : l.Details!.PreviousPrice!.Value,
                l.LineType == InvoiceLineType.AdditionalService ? l.TotalAmount : l.Details!.NewPrice!.Value,
                l.NetAmount, l.VatAmount, l.TotalAmount)
            {
                ProductN = l.ProductN, VariantN = l.VariantN, Sku = l.Sku
            }).ToList(),
            i.NetAmount, i.VatAmount, i.TotalAmount, d.DueBefore!.Value, i.Number, i.ActorName);
    }
}
