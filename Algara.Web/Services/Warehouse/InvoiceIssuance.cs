using System.Security.Cryptography;
using System.Text.Json;
using Algara.Data.Models;
using Algara.Web.ViewModels.Admin;

namespace Algara.Web.Services.Warehouse;

public sealed record InvoiceRequest(Guid SubmissionId, int CompanyN, int? ReceiptN, int RecipientN,
    int? MethodN, string Fingerprint, long? PaymentN = null, bool NoExternalAdvance = false,
    CombinedSelection? Combined = null);

public static class InvoiceIssuance
{
    public static string? BlockReason(InvoicePage draft, bool registeringExternal = false, bool reviewingAdvance = false)
    {
        if (draft.Number != null) return "Фактурата вече е издадена.";
        if (draft.Conflict != null) return draft.Conflict;
        if (!reviewingAdvance && draft is InvoicePreview { NeedsAdvanceCheck: true, NoExternalAdvance: false })
            return "Има капаро или предварително плащане. Проверете за авансова фактура от друга програма.";
        if (draft.Recipient == null || draft.RecipientN == null || draft.BillingPartnerN == null)
            return "Изберете получател с регистрационни данни.";
        if (draft.CompanyN == draft.BillingPartnerN) return "Изберете получател извън собствената фирма.";
        if (!Registered(draft.Issuer) || string.IsNullOrWhiteSpace(draft.Issuer.VatNumber))
            return "Попълнете име, регистрационен номер, ДДС номер и адрес на доставчика в „Контрагенти“.";
        if (!Registered(draft.Recipient))
            return "За издаване са нужни име, регистрационен номер и адрес на получателя в „Контрагенти“.";
        if (draft.MethodN is null or <= 0 || string.IsNullOrWhiteSpace(draft.PaymentMethod))
            return "Изберете активен очакван начин на плащане.";
        if (draft is StandalonePreview && (draft.TaxDate == default || draft.DueOn < draft.InvoiceDate))
            return "Проверете датата на данъчното събитие и падежа.";
        if (draft.TaxDate > draft.InvoiceDate)
            return draft is AdvancePreview ? "Плащането е с бъдеща дата." : "Датата на данъчното събитие е след датата на издаване.";
        if (draft is ProformaPreview && draft.LastNumber is null or < 0 or long.MaxValue)
            return "Проверете фирмената номерация на проформите в „Служебни регистри“.";
        if (draft is not ProformaPreview && (draft.LastNumber is null or < 0 or > InvoiceNumber.MaxIssuedNumber ||
            !registeringExternal && draft.LastNumber == InvoiceNumber.MaxIssuedNumber))
            return "Проверете фирмената номерация на фактурите в „Служебни регистри“.";
        var t = draft.Totals;
        if (draft is AdvancePreview advance)
        {
            var payment = advance.Payment;
            var expected = InvoiceDraftTotals.ForAdvance(payment.Amount);
            return !payment.Transferred && payment.N > 0 && payment.OrderN > 0 && payment.PaidOn != default &&
                payment.Amount > 0 && payment.Amount == decimal.Round(payment.Amount, 2) && payment.Amount == t.Total &&
                t.Net == expected.Net && t.Vat == expected.Vat && t.Lines.Count == 0 &&
                !string.IsNullOrWhiteSpace(advance.Name) ? null : "Проверете сумата на авансовото плащане.";
        }
        var deductions = (draft as InvoicePreview)?.Deductions ?? [];
        if (t.Lines.Any(l => l.Item.VatRate != 20m))
            return "Издаването по разписка засега е достъпно само за продажби с 20% ДДС.";
        var sources = new HashSet<int>();
        if (deductions.Any(a => !a.IsValid(draft.InvoiceDate) || !sources.Add(a.InvoiceN) ||
                a.CreditNotes?.Any(c => !sources.Add(c.InvoiceN)) == true))
            return "Проверете номерата и сумите на авансовите фактури.";
        if (t.Total < 0 || t.Net < 0 || t.Vat < 0)
            return "Авансите надвишават продажбата или има разлика в ДДС. Проверете сумите и необходимите известия.";
        if (t.Total == 0 && !deductions.Any(a => a.RemainingTotal > 0) || t.Lines.Count == 0 ||
            t.Net + t.Vat != t.Total || t.Net != t.Lines.Sum(l => l.Net) - deductions.Sum(d => d.RemainingNet) ||
            t.Vat != t.Lines.Sum(l => l.Vat) - deductions.Sum(d => d.RemainingVat) ||
            t.Total != t.Lines.Sum(l => l.Total) - deductions.Sum(d => d.RemainingTotal))
            return "Проверете редовете и общата стойност на продажбата.";
        return null;
    }

    internal static bool Registered(InvoiceParty party) => !string.IsNullOrWhiteSpace(party.Name) &&
        !string.IsNullOrWhiteSpace(party.RegistrationNumber) && !string.IsNullOrWhiteSpace(party.Address);

    // Hash only detached values. A later credit, changed recipient or a new day requires another review.
    public static string Fingerprint(InvoicePage draft)
    {
        var common = DocumentFingerprint(draft);
        if (draft is not ProformaPreview p) return common;
        return Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            common, p.SourceOrderN, p.OrderVersion, p.Kind, p.Remarks, p.OrderTotal, p.PaidAtIssue,
            p.RecipientSnapshot, Prices = p.Totals.Lines.Select(l => l.Item.UnitPrice)
        })));
    }

    private static string DocumentFingerprint(InvoicePage draft) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            draft.CompanyN, draft.Issuer, draft.RecipientN, draft.BillingPartnerN, draft.Recipient,
            Standalone = (draft as StandalonePreview)?.RecipientSnapshot,
            Sale = draft is InvoicePreview sale ? new { sale.Receipt, sale.Store, sale.CreditNumbers,
                sale.Deductions, sale.UnbilledPayments, sale.NoExternalAdvance } : null,
            Parts = draft is InvoicePreview { Combined: true } combined ? combined.Parts.Select(p => new
            {
                p.Receipt, p.Store, p.CreditNumbers, p.Paid, p.NoExternalAdvance, p.UnbilledPayments,
                Items = p.Lines.Select(l => l.Item.N), Advances = p.Deductions.Select(d => d.InvoiceN)
            }) : null,
            Advance = draft is AdvancePreview advance ? new { advance.Payment, advance.Name } : null,
            draft.InvoiceDate, draft.TaxDate, draft.DueOn,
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

    public static Invoice Create(InvoicePage draft, Guid submissionId, string number,
        string actorId, string actorName, DateTime now)
    {
        var invoice = new Invoice
        {
            CompanyN = draft.CompanyN, PartnerN = draft.BillingPartnerN!.Value,
            InvoiceTypeN = draft is ProformaPreview ? InvoiceType.Proforma :
                draft is AdvancePreview ? InvoiceType.Advance : InvoiceType.Sale,
            InvoiceNumberN = draft is ProformaPreview ? InvoiceNumber.Proforma : InvoiceNumber.Issued, Number = number,
            Direction = DocumentDirection.Outgoing, InvoiceDate = draft.InvoiceDate, TaxDate = draft.TaxDate,
            DueOn = draft.DueOn, PayType = draft.MethodN, PaymentMethod = draft.PaymentMethod,
            IssuerSnapshot = JsonSerializer.Serialize(draft.Issuer), PartnerSnapshot = JsonSerializer.Serialize(draft.Recipient),
            NetAmount = draft.Totals.Net, VatAmount = draft.Totals.Vat, TotalAmount = draft.Totals.Total,
            SubmissionId = submissionId, ActorId = actorId, ActorName = actorName, CreatedAtUtc = now,
            Items = draft.Totals.Lines.Select(CopyLine).ToList()
        };
        var audit = new InvoiceHistory { ActorId = actorId, ActorName = actorName, CreatedAtUtc = now, Action = "Issued" };
        invoice.History.Add(audit);
        if (draft is AdvancePreview advance)
        {
            invoice.Details = new InvoiceDetail
            {
                CompanyN = invoice.CompanyN, InvoiceTypeN = InvoiceType.Advance,
                OrderN = advance.OrderN, PaymentN = advance.Payment.N
            };
            invoice.Items.Add(new InvoiceItem
            {
                LineType = InvoiceLineType.Advance, Name = advance.Name, Quantity = 1, Unit = "бр.",
                IsService = true, UnitPrice = invoice.NetAmount, VatRate = 20m, NetAmount = invoice.NetAmount,
                VatAmount = invoice.VatAmount, TotalAmount = invoice.TotalAmount
            });
            audit.Details = JsonSerializer.Serialize(new { Number = number, advance.Payment, submissionId });
        }
        else if (draft is StandalonePreview or ProformaPreview)
        {
            if (draft is ProformaPreview proforma)
            {
                invoice.Proforma = new Proforma
                {
                    RecipientN = proforma.RecipientN!.Value, RecipientSnapshot = proforma.RecipientSnapshot,
                    OrderN = proforma.SourceOrderN, Kind = proforma.Kind, Remarks = proforma.Remarks,
                    OrderTotal = proforma.OrderTotal, PaidAtIssue = proforma.PaidAtIssue
                };
                audit.Action = "ProformaIssued";
            }
            else
            {
                invoice.Standalone = new StandaloneInvoice
                {
                    RecipientN = draft.RecipientN!.Value, RecipientSnapshot = ((StandalonePreview)draft).RecipientSnapshot
                };
                audit.Action = "StandaloneIssued";
            }
            foreach (var (item, line) in invoice.Items.Zip(draft.Totals.Lines))
            {
                item.DocumentItemN = null;
                if (line.Item.ProductN == 0) item.ProductN = null;
                item.GrossUnitPrice = line.Item.UnitPrice;
                item.StandaloneInvoice = invoice.Standalone;
                item.Proforma = invoice.Proforma;
            }
            audit.Details = JsonSerializer.Serialize(new { number, submissionId, draft.RecipientN,
                draft.Totals.Total, Fingerprint = Fingerprint(draft) });
        }
        else
        {
            var sale = (InvoicePreview)draft;
            var items = invoice.Items.ToDictionary(i => i.DocumentItemN!.Value);
            var sources = new Dictionary<int, int>();
            foreach (var part in sale.Groups)
            {
                var source = part.Receipt;
                invoice.Receipts.Add(new InvoiceReceipt
                {
                    DocumentN = source.N, OrderN = source.OrderN, Number = source.Number, Store = part.Store,
                    // A non-null link date identifies a part of a combined invoice in credit calculations.
                    DocumentDate = sale.Combined ? source.DocumentDate : null,
                    CreditNumbers = JsonSerializer.Serialize(part.CreditNumbers), DepositAtIssue = source.DepositAtIssue
                });
                if (!sale.Combined) continue;
                foreach (var line in part.Lines) items[line.Item.N].ReceiptDocumentN = source.N;
                foreach (var advanceItem in part.Deductions) sources.Add(advanceItem.InvoiceN, source.N);
            }
            foreach (var deduction in sale.Deductions)
            {
                if (deduction.SourceInvoiceItemN <= 0)
                    throw new InvalidOperationException("Missing advance invoice line.");
                invoice.Items.Add(new InvoiceItem
                {
                    LineType = InvoiceLineType.AdvanceDeduction, SourceInvoiceItemN = deduction.SourceInvoiceItemN,
                    ReceiptDocumentN = sale.Combined ? sources[deduction.InvoiceN] : null,
                    Name = "Приспаднат аванс", Unit = "бр.", Quantity = 1, IsService = true,
                    UnitPrice = -deduction.RemainingNet, VatRate = 20m, NetAmount = -deduction.RemainingNet,
                    VatAmount = -deduction.RemainingVat, TotalAmount = -deduction.RemainingTotal,
                    Details = deduction.CreditNotes is { Length: > 0 } ? new InvoiceItemDetail
                    {
                        CreditNotes = JsonSerializer.Serialize(deduction.CreditNotes)
                    } : null
                });
            }
            audit.Details = sale.Combined ? JsonSerializer.Serialize(new
            {
                Number = number, submissionId, sale.Totals.Total, sale.Deductions,
                Receipts = sale.Parts.Select(p => new { p.Receipt, p.CreditNumbers, p.UnbilledPayments, p.NoExternalAdvance, p.Paid })
            }) : JsonSerializer.Serialize(new { Number = number, ReceiptN = sale.Receipt.N, sale.Receipt.OrderN,
                sale.CreditNumbers, sale.Deductions, sale.UnbilledPayments, sale.NoExternalAdvance, sale.Totals.Total, submissionId });
        }
        return invoice;
    }

    // Reprinting never queries live partner fields, payment balances, products or credit documents.
    public static AdvancePreview ReadAdvance(Invoice invoice)
    {
        var link = invoice.Details ?? throw new InvalidOperationException("Missing advance payment link.");
        var line = invoice.Items.Single(l => l.LineType == InvoiceLineType.Advance);
        return new AdvancePreview
        {
            CompanyN = invoice.CompanyN, Number = invoice.Number, InvoiceDate = invoice.InvoiceDate,
            IssuedBy = invoice.ActorName, MethodN = invoice.PayType, PaymentMethod = invoice.PaymentMethod,
            Payment = new(link.PaymentN!.Value, link.OrderN!.Value, invoice.TaxDate, line.TotalAmount), Name = line.Name,
            Issuer = JsonSerializer.Deserialize<InvoiceParty>(invoice.IssuerSnapshot)!,
            Recipient = JsonSerializer.Deserialize<InvoiceParty>(invoice.PartnerSnapshot)!,
            BillingPartnerN = invoice.PartnerN, RecipientN = invoice.PartnerN,
            Totals = new([], invoice.NetAmount, invoice.VatAmount, invoice.TotalAmount)
        };
    }

    // The advance row is immutable. Use only its issued amounts and the credits
    // frozen with the deduction, never today's payment or credit balance.
    private static AdvanceDeduction ReadDeduction(InvoiceItem item)
    {
        if (item.SourceInvoiceItem is not { LineType: InvoiceLineType.Advance, Invoice: { } source } original ||
            source.InvoiceTypeN != InvoiceType.Advance || item.SourceInvoiceItemN != original.N)
            throw new InvalidOperationException("Missing original advance line.");
        var result = new AdvanceDeduction(source.N, source.Number, source.InvoiceDate,
            original.NetAmount, original.VatAmount, original.TotalAmount,
            item.Details?.CreditNotes is { } json ? JsonSerializer.Deserialize<AdvanceCredit[]>(json) : null)
        {
            SourceInvoiceItemN = original.N
        };
        if (result.RemainingNet != -item.NetAmount || result.RemainingVat != -item.VatAmount ||
            result.RemainingTotal != -item.TotalAmount)
            throw new InvalidOperationException("Inconsistent advance deduction.");
        return result;
    }

    public static InvoicePreview Read(Invoice invoice)
    {
        var sources = invoice.Receipts.OrderBy(r => r.DocumentDate).ThenBy(r => CombinedInvoice.NumberOrder(r.Number))
            .ThenBy(r => r.DocumentN).ToArray();
        var source = sources.First();
        // A late receipt can postdate both the tax event and the original external invoice.
        // Use the exact linked header even after cancellation, never the order's current receipt.
        var lateReceipt = sources.Length == 1 && source.Document is { HandoverOn: not null };
        var grouped = invoice.Items.Where(i => i.LineType == InvoiceLineType.Sale)
            .OrderBy(i => i.DocumentItemN).ToLookup(i => i.ReceiptDocumentN);
        var deductions = invoice.Items.Where(i => i.LineType == InvoiceLineType.AdvanceDeduction)
            .OrderBy(d => d.SourceInvoiceItem!.InvoiceN).ToLookup(d => d.ReceiptDocumentN);
        static InvoiceDraftLine ReadLine(InvoiceItem i) => new(new DocumentItem
        {
            N = i.DocumentItemN!.Value, ProductN = i.ProductN!.Value, VariantN = i.VariantN, Name = i.Name, Sku = i.Sku,
            Specification = i.Specification, Unit = i.Unit, VatRate = i.VatRate, IsService = i.IsService
        }, i.Quantity, i.UnitPrice, i.Discount, i.Adjusted, i.NetAmount, i.VatAmount, i.TotalAmount);
        var parts = sources.Select(r =>
        {
            int? key = sources.Length == 1 ? null : r.DocumentN;
            var date = lateReceipt ? r.Document.DocumentDate : r.DocumentDate ?? invoice.TaxDate;
            return new InvoicePart(new(r.DocumentN, r.OrderN, r.Number, date, r.DepositAtIssue),
                r.Store, JsonSerializer.Deserialize<string[]>(r.CreditNumbers)!, grouped[key].Select(ReadLine).ToArray(),
                deductions[key].Select(ReadDeduction).ToArray());
        }).ToArray();
        var lines = parts.SelectMany(p => p.Lines).ToList();
        if (lines.Count + parts.Sum(p => p.Deductions.Length) != invoice.Items.Count)
            throw new InvalidOperationException("Missing invoice receipt link.");
        return new InvoicePreview
        {
            CompanyN = invoice.CompanyN, Number = invoice.Number, InvoiceDate = invoice.InvoiceDate,
            IssuedBy = invoice.ActorName, Store = source.Store, MethodN = invoice.PayType,
            PaymentMethod = invoice.PaymentMethod, DueOn = invoice.DueOn,
            Receipt = parts[0].Receipt, Parts = parts.Length > 1 ? parts : [],
            HistoricalTaxDate = lateReceipt ? invoice.TaxDate : null,
            CreditNumbers = parts.Length > 1 ? [] : parts[0].CreditNumbers,
            Deductions = parts.SelectMany(p => p.Deductions).ToArray(),
            Issuer = JsonSerializer.Deserialize<InvoiceParty>(invoice.IssuerSnapshot)!,
            Recipient = JsonSerializer.Deserialize<InvoiceParty>(invoice.PartnerSnapshot)!,
            BillingPartnerN = invoice.PartnerN, RecipientN = invoice.PartnerN,
            Totals = new(lines, invoice.NetAmount, invoice.VatAmount, invoice.TotalAmount)
        };
    }
}
