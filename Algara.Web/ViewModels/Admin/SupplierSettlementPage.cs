using Algara.Web.Services.Inquiries;
using Microsoft.AspNetCore.Mvc;

namespace Algara.Web.ViewModels.Admin;

public sealed class SupplierSettlementInput
{
    public Guid SubmissionId { get; set; }
    public int CompanyN { get; set; }
    public int? DeliveryN { get; set; }
    public int? InvoiceN { get; set; }
    public bool Offset { get; set; }
    public string? Target { get; set; }
    public int? MethodN { get; set; }
    public DateOnly? PaidOn { get; set; }
    [ModelBinder(typeof(InquiryPriceBinder))] public decimal Amount { get; set; }
    public string? Note { get; set; }
}

public sealed record SupplierSettlementEntry(DateOnly PaidOn, DateTime CreatedAtUtc, string Kind,
    decimal Amount, string Actor, string? Note, string? Method, int? RelatedDeliveryN = null,
    int? RelatedInvoiceN = null, string? RelatedNumber = null);

public sealed class SupplierSettlementPage
{
    public required SupplierSettlementInput Input { get; init; }
    public required WarehouseBill Source { get; init; }
    public DateOnly Today { get; init; }
    public string? Error { get; set; }
    public string Token { get; set; } = "";
    public List<WarehouseBill> Targets { get; set; } = [];
    public List<WarehouseOption> Methods { get; set; } = [];
    public List<SupplierSettlementEntry> Entries { get; set; } = [];
    public WarehouseBill? Target => Targets.SingleOrDefault(t => t.SettlementKey == Input.Target);
    public string? Method => Methods.SingleOrDefault(m => m.N == Input.MethodN)?.Name;
    public decimal Limit => Input.Offset ? Math.Min(-Source.Balance, Target?.Balance ?? 0m) : -Source.Balance;
    public decimal? HistoricalLimit { get; set; }
    public bool CanSubmit => Source.Balance < 0 && (Input.Offset ? Targets.Count > 0 : Methods.Count > 0);
    public string Title => Input.Offset ? "Прихващане" : "Получени пари от доставчик";
}

public sealed record SupplierSettlementLinks(int? DeliveryN, int? InvoiceN, decimal Balance);
