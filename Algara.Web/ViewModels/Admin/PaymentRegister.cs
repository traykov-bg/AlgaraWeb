using System.ComponentModel.DataAnnotations;
using System.Globalization;
using Algara.Data.Models;

namespace Algara.Web.ViewModels.Admin;

public sealed class PaymentRegisterFilter
{
    [StringLength(200)]
    public string? Search { get; set; }
    public PaymentRegisterKind? Kind { get; set; }
    [Range(1, int.MaxValue)] public int? OrderN { get; set; }
    [Range(1, int.MaxValue)] public int? DocumentN { get; set; }
    [Range(1, int.MaxValue)] public int? PartnerN { get; set; }
    [Range(1, int.MaxValue)] public int? MethodN { get; set; }
    public DateOnly? From { get; set; }
    public DateOnly? To { get; set; }

    public Dictionary<string, string> RouteValues()
    {
        var values = new Dictionary<string, string>();
        if (Search is { Length: > 0 }) values[nameof(Search)] = Search;
        if (Kind.HasValue) values[nameof(Kind)] = Kind.Value.ToString();
        if (OrderN.HasValue) values[nameof(OrderN)] = OrderN.Value.ToString(CultureInfo.InvariantCulture);
        if (DocumentN.HasValue) values[nameof(DocumentN)] = DocumentN.Value.ToString(CultureInfo.InvariantCulture);
        if (PartnerN.HasValue) values[nameof(PartnerN)] = PartnerN.Value.ToString(CultureInfo.InvariantCulture);
        if (MethodN.HasValue) values[nameof(MethodN)] = MethodN.Value.ToString(CultureInfo.InvariantCulture);
        if (From.HasValue) values[nameof(From)] = From.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        if (To.HasValue) values[nameof(To)] = To.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        return values;
    }
}

public enum PaymentRegisterKind
{
    Receipt = (int)PaymentEntryKind.Receipt,
    Correction = (int)PaymentEntryKind.Correction,
    Refund = (int)PaymentEntryKind.Refund,
    Allocation = (int)PaymentEntryKind.Allocation,
    Supplier = 4,
    SupplierRefund = 5
}

public sealed class PaymentRegisterRow
{
    public long N { get; init; }
    public int? InvoiceN { get; init; }
    public string? InvoiceNumber { get; init; }
    public int? OrderN { get; init; }
    public int? DocumentN { get; init; }
    public bool CreditReceipt { get; init; }
    public bool UnlinkedRefund { get; init; }
    public string? Number { get; init; }
    public string? Store { get; init; }
    public string? Party { get; init; }
    public int? PartnerN { get; init; }
    public DateOnly PaidOn { get; init; }
    public PaymentRegisterKind Kind { get; init; }
    public decimal Amount { get; init; }
    public int? MethodN { get; init; }
    public string Method { get; init; } = "";
    public string? Location { get; init; }
    public string Actor { get; init; } = "";
    public string? Note { get; init; }
    public long? ReversesN { get; init; }
    public int? RelatedOrderN { get; init; }
    public bool HasAttachment { get; init; }
}

public sealed record PaymentRegisterSubtotal(PaymentRegisterKind Kind, int Count, decimal Amount);
public sealed class PaymentRegisterTotals(IReadOnlyList<PaymentRegisterSubtotal> groups)
{
    public int Count => groups.Sum(g => g.Count);
    public decimal Customer => groups.Where(g => g.Kind is not (PaymentRegisterKind.Allocation or PaymentRegisterKind.Supplier or PaymentRegisterKind.SupplierRefund)).Sum(g => g.Amount);
    public decimal Supplier => groups.Where(g => g.Kind is PaymentRegisterKind.Supplier or PaymentRegisterKind.SupplierRefund).Sum(g => g.Amount);
    public decimal Net => Customer + Supplier;
    public int Transfers => groups.Where(g => g.Kind == PaymentRegisterKind.Allocation).Sum(g => g.Count);
}

public sealed class PaymentRegister
{
    public bool CanViewSuppliers { get; init; }
    public bool CanViewSales { get; init; }
    public required PaymentRegisterFilter Filter { get; init; }
    public required IReadOnlyList<PaymentMethod> Methods { get; init; }
    public required ReportPager Pager { get; init; }
    public required PaymentRegisterTotals Totals { get; init; }
    public required IReadOnlyList<PaymentRegisterRow> Rows { get; init; }
    public string? Company { get; init; }
}
