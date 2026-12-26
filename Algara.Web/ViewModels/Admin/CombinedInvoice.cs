namespace Algara.Web.ViewModels.Admin;

public sealed record CombinedSelection(int[] ReceiptNs, int[] CheckedReceiptNs)
{
    public bool IsValid => ReceiptNs.Length >= 2 && ReceiptNs.All(n => n > 0) &&
        ReceiptNs.Distinct().Count() == ReceiptNs.Length &&
        CheckedReceiptNs.Distinct().Count() == CheckedReceiptNs.Length &&
        !CheckedReceiptNs.Except(ReceiptNs).Any();
}

public sealed record CombinedCandidate(InvoicePreview Draft, string Buyer, decimal Paid, string? Blocked)
{
    public decimal Sale => Draft.Totals.Lines.Sum(l => l.Total);
    public decimal Due => Math.Max(0, Sale - Paid);
}

public sealed record CombinedExcluded(int N, string Number, int OrderN, DateOnly Date, string Reason);

public sealed record CombinedInvoicePage(List<WarehouseOption> Companies, int? RecipientN,
    List<CombinedCandidate> Rows, List<CombinedExcluded> Excluded, List<WarehouseOption> Methods,
    int[] Selected, int? MethodN, string? Warning);
