using System.Text.Json;
using Algara.Data.Models;
using Algara.Web.Services.Payments;
using Algara.Web.ViewModels.Admin;

namespace Algara.Web.Services.Warehouse;

public static class ProformaRules
{
    public static string DefaultKind(ProformaSource source) =>
        source.DepositDue > 0 ? "Deposit" : source.Paid > 0 ? "Balance" : "Full";

    public static (InvoiceDraftTotals? Totals, string? Error) Calculate(
        ProformaSource source, InvoiceDraftTotals all, string kind)
    {
        if (all.Total != source.Total || all.Lines.Count == 0 || !PaymentRules.Money(source.Total) ||
            source.Paid < 0 || source.Paid != decimal.Round(source.Paid, 2))
            return (null, "Проверете редовете, стойността и плащанията по поръчката.");
        if (source.Balance <= 0) return (null, "Поръчката е платена изцяло. Няма сума за плащане.");
        if (kind == "Full") return (all, null);
        if (kind is not ("Deposit" or "Balance")) return (null, "Изберете сума на проформата.");
        var deposit = kind == "Deposit";
        var value = deposit ? source.DepositDue : source.Balance;
        if (!PaymentRules.Money(value)) return (null, "Няма дължимо капаро. Изберете друга сума.");
        var line = new DocumentItem
        {
            Name = $"{(deposit ? "Капаро" : "Остатък")} по поръчка №{source.N}",
            Quantity = 1, UnitPrice = value, UnitPriceIncludesVat = true, Unit = "бр.", VatRate = 20m, IsService = true
        };
        return (InvoiceDraftTotals.Calculate([line], []), null);
    }

    public static string? Check(ProformaPreview draft)
    {
        if (draft.DueOn is not DateOnly expires || expires < draft.InvoiceDate)
            return "Валидността не може да приключва преди датата на издаване.";
        if (draft.Remarks is { } remarks && (remarks.Length > 250 ||
            remarks.Any(c => char.IsControl(c) && c is not ('\n' or '\r'))))
            return "Въведете бележка до 250 знака.";
        if (draft.Kind is not ("Full" or "Deposit" or "Balance") ||
            draft.SourceOrderN == null && (draft.Kind != "Full" || draft.PaidAtIssue != 0m) ||
            draft.Kind == "Full" && draft.OrderTotal != draft.Totals.Total ||
            draft.Kind == "Balance" && draft.Requested != draft.OrderTotal - draft.PaidAtIssue ||
            draft.PaidAtIssue < 0 || !PaymentRules.Money(draft.Requested) ||
            draft.Requested > draft.OrderTotal - draft.PaidAtIssue)
            return "Проверете исканата сума и плащанията по поръчката.";
        return InvoiceIssuance.BlockReason(draft);
    }

    public static ProformaPreview Read(Invoice invoice, DateOnly today, decimal? paid, decimal? balance)
    {
        var p = invoice.Proforma ?? throw new InvalidOperationException("Липсва проформа.");
        return new ProformaPreview
        {
            N = invoice.N, CompanyN = invoice.CompanyN, Number = invoice.Number, InvoiceDate = invoice.InvoiceDate,
            Today = today, DueOn = invoice.DueOn, IssuedBy = invoice.ActorName, MethodN = invoice.PayType,
            PaymentMethod = invoice.PaymentMethod, BillingPartnerN = invoice.PartnerN, RecipientN = p.RecipientN,
            RecipientSnapshot = p.RecipientSnapshot, SourceOrderN = p.OrderN, ConvertedOrderN = p.ConvertedOrderN,
            SiteName = p.RecipientN == invoice.PartnerN ? null : SalesQueries.Party(p.RecipientSnapshot, true),
            Remarks = p.Remarks, Kind = p.Kind, OrderTotal = p.OrderTotal, PaidAtIssue = p.PaidAtIssue,
            CurrentPaid = paid, CurrentBalance = balance,
            Issuer = JsonSerializer.Deserialize<InvoiceParty>(invoice.IssuerSnapshot)!,
            Recipient = JsonSerializer.Deserialize<InvoiceParty>(invoice.PartnerSnapshot)!,
            Totals = StandaloneInvoiceRules.ReadLines(invoice)
        };
    }
}
