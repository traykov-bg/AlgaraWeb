using Algara.Web.ViewModels.Admin;

namespace Algara.Web.Services.Warehouse;

public static class CombinedInvoice
{
    // Outgoing document numbers are stored as unpadded decimal strings, local to each store.
    internal static long NumberOrder(string number) => long.TryParse(number,
        System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var value)
        ? value : long.MaxValue;

    public static (InvoicePreview? Draft, string? Error) Prepare(int recipientN, CombinedSelection selection,
        int? methodN, IReadOnlyList<CombinedCandidate> rows)
    {
        if (!selection.IsValid || rows.Count != selection.ReceiptNs.Length ||
            !selection.ReceiptNs.ToHashSet().SetEquals(rows.Select(r => r.Draft.Receipt.N)) ||
            rows.Select(r => r.Draft.OrderN).Distinct().Count() != rows.Count)
            return (null, "Изберете поне две различни, достъпни разписки на една фирма. Проверете за вече издадена фактура или приключен отчет.");

        var ordered = rows.OrderBy(r => r.Draft.Receipt.DocumentDate)
            .ThenBy(r => NumberOrder(r.Draft.Receipt.Number)).ThenBy(r => r.Draft.Receipt.N).ToArray();
        var first = ordered[0].Draft;
        if (recipientN <= 0 || ordered.Any(r => r.Draft.CompanyN != first.CompanyN ||
            r.Draft.RecipientN != recipientN || r.Draft.BillingPartnerN != recipientN))
            return (null, "Всички разписки трябва да са на избраната фирма или нейни обекти.");
        var method = first.Methods.SingleOrDefault(m => m.N == (methodN ?? first.MethodN));
        if (method == null || !methodN.HasValue && ordered.Any(r => r.Draft.MethodN != first.MethodN))
            return (null, "Изберете един очакван начин на плащане за общата фактура.");
        var checks = selection.CheckedReceiptNs.ToHashSet();
        foreach (var row in ordered)
        {
            var draft = row.Draft with { MethodN = method.N, PaymentMethod = method.Name,
                NoExternalAdvance = checks.Contains(row.Draft.Receipt.N) };
            var error = row.Blocked ?? InvoiceIssuance.BlockReason(draft);
            if (draft.NoExternalAdvance && !draft.NeedsAdvanceCheck)
                error = "Данните за авансите са променени. Проверете ги отново.";
            if (error != null) return (null, $"Разписка №{draft.Receipt.Number} · {error}");
        }

        // Calculate VAT once, in print order. Keep the original quantities, gross values
        // and advance tax splits, even for identical products on different receipts.
        var lines = ordered.SelectMany(r => r.Draft.Totals.Lines.OrderBy(l => l.Item.N)).ToList();
        var deductions = ordered.SelectMany(r => r.Draft.Deductions).ToArray();
        var totals = InvoiceDraftTotals.Allocate(lines).Deduct(deductions);
        var parts = new List<InvoicePart>();
        var index = 0;
        foreach (var row in ordered)
        {
            var draft = row.Draft;
            var items = lines.GetRange(index, draft.Totals.Lines.Count).ToArray();
            index += items.Length;
            if (items.Sum(l => l.Net) < draft.Deductions.Sum(a => a.RemainingNet) ||
                items.Sum(l => l.Vat) < draft.Deductions.Sum(a => a.RemainingVat))
                return (null, $"Разписка №{draft.Receipt.Number} · След закръгляване остава отрицателна основа или ДДС. Проверете авансите.");
            parts.Add(new(draft.Receipt, draft.Store, draft.CreditNumbers, items, draft.Deductions,
                row.Paid, draft.UnbilledPayments, checks.Contains(draft.Receipt.N)));
        }
        // Different payment terms belong to their respective orders. Only a shared
        // deadline can be printed as the due date of the entire invoice.
        var dates = ordered.Where(r => r.Due > 0).Select(r => r.Draft.DueOn).Distinct().ToArray();
        var result = first with
        {
            Parts = parts.ToArray(), Totals = totals, Deductions = deductions, CreditNumbers = [],
            MethodN = method.N, PaymentMethod = method.Name, DueOn = dates.Length == 1 ? dates[0] : null,
            UnbilledPayments = [], NoExternalAdvance = checks.Count > 0, RequestedDetails = null
        };
        return InvoiceIssuance.BlockReason(result) is { } reason ? (null, reason) : (result, null);
    }
}
