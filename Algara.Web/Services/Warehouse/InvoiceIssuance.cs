using System.Security.Cryptography;
using System.Text.Json;
using Algara.Data.Models;
using Algara.Web.ViewModels.Admin;

namespace Algara.Web.Services.Warehouse;

public sealed record InvoiceRequest(Guid SubmissionId, int CompanyN, int ReceiptN, int RecipientN,
    int? MethodN, string Fingerprint);

public static class InvoiceIssuance
{
    public static string? BlockReason(InvoicePreview draft)
    {
        if (draft.Number != null) return "Фактурата вече е издадена.";
        if (draft.Receipt.DepositAtIssue > 0)
            return "Разписката е с капаро. Издаването ще бъде достъпно след добавянето на авансови фактури.";
        if (draft.Recipient == null || draft.RecipientN == null || draft.BillingPartnerN == null)
            return "Изберете получател с регистрационни данни.";
        if (draft.CompanyN == draft.BillingPartnerN) return "Изберете получател извън собствената фирма.";
        if (!Registered(draft.Issuer) || string.IsNullOrWhiteSpace(draft.Issuer.VatNumber))
            return "Попълнете име, регистрационен номер, ДДС номер и адрес на доставчика в „Контрагенти“.";
        if (!Registered(draft.Recipient))
            return "За издаване са нужни име, регистрационен номер и адрес на получателя в „Контрагенти“.";
        if (draft.MethodN is null or <= 0 || string.IsNullOrWhiteSpace(draft.PaymentMethod))
            return "Изберете активен очакван начин на плащане за фактурата.";
        if (draft.Receipt.DocumentDate > draft.InvoiceDate)
            return "Датата на разписката е след датата на издаване.";
        if (draft.LastNumber is null or < 0 or >= InvoiceNumber.MaxIssuedNumber)
            return "Проверете фирмената номерация на фактурите в „Служебни регистри“.";
        if (draft.Totals.Lines.Any(l => l.Item.VatRate != 20m))
            return "Издаването по разписка засега е достъпно само за продажби с 20% ДДС.";
        if (draft.Totals.Total <= 0 || draft.Totals.Lines.Count == 0 ||
            draft.Totals.Net + draft.Totals.Vat != draft.Totals.Total ||
            draft.Totals.Net != draft.Totals.Lines.Sum(l => l.Net) ||
            draft.Totals.Vat != draft.Totals.Lines.Sum(l => l.Vat) ||
            draft.Totals.Total != draft.Totals.Lines.Sum(l => l.Total))
            return "Проверете редовете и общата стойност на продажбата.";
        return null;
    }

    private static bool Registered(InvoiceParty party) => !string.IsNullOrWhiteSpace(party.Name) &&
        !string.IsNullOrWhiteSpace(party.RegistrationNumber) && !string.IsNullOrWhiteSpace(party.Address);

    // Hash only detached values. A later credit, changed recipient or a new day requires another review.
    public static string Fingerprint(InvoicePreview draft) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            draft.CompanyN, draft.Issuer, draft.RecipientN, draft.BillingPartnerN, draft.Recipient,
            draft.Receipt, draft.Store, draft.CreditNumbers, draft.InvoiceDate, draft.DueOn,
            draft.MethodN, draft.PaymentMethod, draft.Totals.Net, draft.Totals.Vat, draft.Totals.Total,
            Lines = draft.Totals.Lines.Select(CopyLine)
        })));

    private static InvoiceItem CopyLine(InvoiceDraftLine line) => new()
    {
        DocumentItemN = line.Item.N, ProductN = line.Item.ProductN, VariantN = line.Item.VariantN,
        Name = line.Item.Name, Sku = line.Item.Sku, Specification = line.Item.Specification,
        Unit = line.Item.Unit, Quantity = line.Quantity, UnitPrice = line.UnitNet, Discount = line.Discount,
        VatRate = line.Item.VatRate, NetAmount = line.Net, VatAmount = line.Vat, TotalAmount = line.Total,
        Adjusted = line.Adjusted, IsService = line.Item.IsService
    };

    public static Invoice Create(InvoicePreview draft, Guid submissionId, string number,
        string actorId, string actorName, DateTime now)
    {
        var source = draft.Receipt;
        return new Invoice
        {
            CompanyN = draft.CompanyN, PartnerN = draft.BillingPartnerN!.Value,
            InvoiceTypeN = InvoiceType.Sale, InvoiceNumberN = InvoiceNumber.Issued, Number = number,
            Direction = DocumentDirection.Outgoing, InvoiceDate = draft.InvoiceDate, TaxDate = source.DocumentDate,
            DueOn = draft.DueOn, PayType = draft.MethodN, PaymentMethod = draft.PaymentMethod,
            IssuerSnapshot = JsonSerializer.Serialize(draft.Issuer), PartnerSnapshot = JsonSerializer.Serialize(draft.Recipient),
            NetAmount = draft.Totals.Net, VatAmount = draft.Totals.Vat, TotalAmount = draft.Totals.Total,
            SubmissionId = submissionId, ActorId = actorId, ActorName = actorName, CreatedAtUtc = now,
            Items = draft.Totals.Lines.Select(CopyLine).ToList(),
            Receipts = [new InvoiceReceipt
            {
                DocumentN = source.N, OrderN = source.OrderN, Number = source.Number, Store = draft.Store,
                CreditNumbers = JsonSerializer.Serialize(draft.CreditNumbers), DepositAtIssue = source.DepositAtIssue
            }],
            History = [new InvoiceHistory
            {
                ActorId = actorId, ActorName = actorName, CreatedAtUtc = now, Action = "Issued",
                Details = JsonSerializer.Serialize(new { Number = number, ReceiptN = source.N, source.OrderN,
                    draft.CreditNumbers, draft.Totals.Total, submissionId })
            }]
        };
    }

    // Reprinting never queries live partner fields, payment balances, products or credit documents.
    public static InvoicePreview Read(Invoice invoice)
    {
        var source = invoice.Receipts.Single();
        var lines = invoice.Items.OrderBy(i => i.DocumentItemN).Select(i => new InvoiceDraftLine(new DocumentItem
        {
            N = i.DocumentItemN, ProductN = i.ProductN, VariantN = i.VariantN, Name = i.Name, Sku = i.Sku,
            Specification = i.Specification, Unit = i.Unit, VatRate = i.VatRate, IsService = i.IsService
        }, i.Quantity, i.UnitPrice, i.Discount, i.Adjusted, i.NetAmount, i.VatAmount, i.TotalAmount)).ToList();
        return new InvoicePreview
        {
            CompanyN = invoice.CompanyN, Number = invoice.Number, InvoiceDate = invoice.InvoiceDate,
            IssuedBy = invoice.ActorName, Store = source.Store, MethodN = invoice.PayType,
            PaymentMethod = invoice.PaymentMethod, DueOn = invoice.DueOn,
            Receipt = new(source.DocumentN, source.OrderN, source.Number, invoice.TaxDate, source.DepositAtIssue),
            CreditNumbers = JsonSerializer.Deserialize<string[]>(source.CreditNumbers)!,
            Issuer = JsonSerializer.Deserialize<InvoiceParty>(invoice.IssuerSnapshot)!,
            Recipient = JsonSerializer.Deserialize<InvoiceParty>(invoice.PartnerSnapshot)!,
            BillingPartnerN = invoice.PartnerN, RecipientN = invoice.PartnerN,
            Totals = new(lines, invoice.NetAmount, invoice.VatAmount, invoice.TotalAmount)
        };
    }
}
