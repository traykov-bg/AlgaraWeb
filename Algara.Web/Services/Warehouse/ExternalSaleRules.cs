using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Algara.Data.Models;
using Algara.Web.Services.Payments;
using Algara.Web.ViewModels.Admin;

namespace Algara.Web.Services.Warehouse;

public sealed record ExternalSaleRequest(Guid SubmissionId, int CompanyN, int ReceiptN, int RecipientN,
    int MethodN, string Fingerprint);

public sealed record ExternalSaleInput(string Number, DateOnly Date, decimal Amount, int MethodN,
    bool NoExternalAdvance, bool ZeroConfirmed, IReadOnlyDictionary<int, string> Decisions);

public static class ExternalSaleRules
{
    // At GET time the operator has yet to confirm any unbilled deposits. Never carry
    // this provisional flag to registration. The POST must supply its own answer.
    public static string? BlockReason(ExternalSalePage page) =>
        InvoiceIssuance.BlockReason(page.Draft with { NoExternalAdvance = true }, registeringExternal: true);

    public static ExternalSaleRequest Request(ExternalSalePage page, Guid id)
    {
        var draft = page.Draft;
        var snapshot = new
        {
            Sale = InvoiceIssuance.Fingerprint(draft), draft.Methods, page.CurrentTotal, page.Paid,
            Credits = page.Credits.Select(c => new
            {
                c.N, c.Number, c.Date, c.ItemN, c.Name, c.Reason, c.Quantity, c.ValueOnly, c.Amount
            })
        };
        return new(id, draft.CompanyN, draft.Receipt.N, draft.RecipientN!.Value, draft.MethodN!.Value,
            Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(snapshot))));
    }

    public static bool TryAmount(string? text, out decimal amount)
    {
        amount = 0;
        return text?.Trim() is { } value && Regex.IsMatch(value, @"\A[0-9]{1,17}(?:[.,][0-9]{1,2})?\z") &&
            PaymentService.Parse(value, out amount);
    }

    public static (InvoicePreview? Sale, string? Error) Review(ExternalSalePage page, ExternalSaleInput input)
    {
        var draft = page.Draft;
        if (!ExternalAdvanceRules.ValidNumber(input.Number))
            return (null, "Въведете десетте цифри на номера от оригинала, включително водещите нули.");
        if (input.Date < draft.TaxDate || input.Date > draft.InvoiceDate)
            return (null, $"Датата на фактурата трябва да е от {draft.TaxDate:dd.MM.yyyy} до {draft.InvoiceDate:dd.MM.yyyy} г.");
        var method = draft.Methods.SingleOrDefault(m => m.N == input.MethodN);
        if (method == null) return (null, "Изберете активен начин на плащане.");
        if (draft.NeedsAdvanceCheck && !input.NoExternalAdvance)
            return (null, "Проверете дали има външна авансова фактура за капарото или предварителните плащания.");
        if (draft.Deductions.Any(a => !a.IsValid(input.Date)))
            return (null, "Проверете датите и сумите на авансите и известията спрямо датата на оригинала.");

        // The invoice date only rules out later receipts. Never guess which same-day
        // or earlier corrections it reflects from their amount or registration order.
        var eligible = page.Credits.Where(c => c.Date <= input.Date).ToArray();
        if (eligible.Length != input.Decisions.Count ||
            eligible.Any(c => !input.Decisions.TryGetValue(c.N, out var answer) || answer is not ("included" or "pending")))
            return (null, "Сверете всяка кредитна разписка до датата на оригинала и отбележете дали е включена.");
        var included = eligible.Where(c => input.Decisions[c.N] == "included").ToArray();
        if (!ConsistentReturns(draft, included))
            return (null, "Проверете дали върнатите бройки и по-ранните намаления по същия ред съвпадат с оригинала.");
        var totals = InvoiceDraftTotals.Calculate(draft.Totals.Lines.Select(l => l.Item),
            included.Select(c => c.Item)).Deduct(draft.Deductions);
        // A later return can depend on a prior price reduction on the same line.
        // Do not lose that value by removing all units without the corresponding discount.
        if (totals.Total != draft.Totals.Total - included.Sum(c => c.Amount))
            return (null, "Проверете последователността на намаленията и върнатите бройки по редовете.");
        var sale = draft with
        {
            InvoiceDate = input.Date, MethodN = method.N, PaymentMethod = method.Name,
            Totals = totals, CreditNumbers = included.Select(c => c.Number).ToArray(),
            NoExternalAdvance = draft.NeedsAdvanceCheck && input.NoExternalAdvance
        };
        if (InvoiceIssuance.BlockReason(sale, registeringExternal: true) is { } error) return (null, error);
        if (input.Amount != totals.Total)
            return (null, $"Сумата от оригинала трябва да съвпада с {totals.Total:N2} € след избраните корекции и аванси.");
        if (totals.Total == 0 && !input.ZeroConfirmed)
            return (null, "Потвърдете нулевата сума при пълно покритие от авансите.");
        return (sale, null);
    }

    private static bool ConsistentReturns(InvoicePreview draft, ExternalSaleCredit[] included)
    {
        var source = draft.Totals.Lines.ToDictionary(l => l.Item.N);
        foreach (var group in included.GroupBy(c => c.ItemN))
        {
            if (!source.TryGetValue(group.Key, out var line)) return false;
            var quantity = line.Quantity;
            var gross = line.Total;
            foreach (var credit in group.OrderBy(c => c.N))
            {
                if (quantity <= 0 || credit.Amount > gross) return false;
                if (!credit.ValueOnly)
                {
                    if (credit.Quantity <= 0 || credit.Quantity > quantity ||
                        credit.Amount != SaleRules.Share(gross, quantity, credit.Quantity, 2)) return false;
                    quantity -= credit.Quantity;
                }
                gross -= credit.Amount;
            }
        }
        return true;
    }

    internal static string SubmissionFingerprint(ExternalSaleInput input) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            input.Number, input.Date, Amount = input.Amount.ToString("F2", System.Globalization.CultureInfo.InvariantCulture),
            input.MethodN, input.NoExternalAdvance, input.ZeroConfirmed,
            Decisions = input.Decisions.OrderBy(x => x.Key)
        })));

    public static Invoice Create(InvoicePreview sale, ExternalSaleInput input, Guid submissionId,
        PreparedPrivateDocument original, string actorId, string actorName, DateTime now)
    {
        var invoice = InvoiceIssuance.Create(sale, submissionId, input.Number, actorId, actorName, now);
        var receipt = invoice.Receipts.Single();
        receipt.ExternalFile = new ExternalSaleFile
        {
            FileName = $"Фактура-{invoice.Number}{original.Extension}", Contents = original.Contents
        };
        var audit = invoice.History.Single();
        audit.Action = "ExternalSaleRegistered";
        audit.Details = JsonSerializer.Serialize(new
        {
            invoice.Number, invoice.InvoiceDate, invoice.TaxDate, invoice.TotalAmount, invoice.PayType,
            ReceiptN = receipt.DocumentN, sale.OrderN, sale.CreditNumbers, input.Decisions, sale.Deductions,
            sale.UnbilledPayments, sale.NoExternalAdvance, input.ZeroConfirmed,
            receipt.ExternalFile.FileName, submissionId, SubmissionFingerprint = SubmissionFingerprint(input),
            PreviousLastNumber = sale.LastNumber,
            LastNumber = ExternalAdvanceRules.LastNumberAfterRegistration(sale.LastNumber!.Value, input.Number)
        });
        return invoice;
    }
}
