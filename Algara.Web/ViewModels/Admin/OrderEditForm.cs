using System.ComponentModel.DataAnnotations;
using Algara.Data.Models;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.ModelBinding.Validation;

namespace Algara.Web.ViewModels.Admin;

public sealed class OrderEditForm
{
    [StringLength(200)] public string Version { get; set; } = "";
    [StringLength(20000)] public string? PreviewToken { get; set; }
    [MaxLength(50)] public List<OrderEditLine> Lines { get; set; } = [];
    [StringLength(30)] public string DeliveryAmount { get; set; } = "0.00";
    [StringLength(1000)] public string Reason { get; set; } = "";
    public bool CustomerAgreed { get; set; }
    [BindNever, ValidateNever] public Order Order { get; set; } = null!;
    [BindNever, ValidateNever] public decimal? PreviewTotal { get; set; }
    [BindNever, ValidateNever] public decimal Paid { get; set; }
    [BindNever, ValidateNever] public decimal DepositShortfall { get; set; }
    [BindNever, ValidateNever] public bool CanViewPayments { get; set; }
    [BindNever, ValidateNever] public bool CourierDelivery { get; set; }
    [BindNever, ValidateNever] public bool Pickup { get; set; }
    [BindNever, ValidateNever] public IReadOnlyDictionary<string, Product> Services { get; set; } = new Dictionary<string, Product>();
}

public sealed class OrderEditLine
{
    public int? ItemN { get; set; }
    public int ProductN { get; set; }
    public int? VariantN { get; set; }
    public int Quantity { get; set; } = 1;
    public bool IsService { get; set; }
    [StringLength(40)] public string? ServiceRole { get; set; }
    [StringLength(500)] public string Name { get; set; } = "";
    [StringLength(30)] public string UnitPrice { get; set; } = "";
    [StringLength(6000)] public string? Comment { get; set; }
    [BindNever, ValidateNever] public string? VariantLabel { get; set; }
    [BindNever, ValidateNever] public bool IndividualManufacture { get; set; }
}

public sealed record OrderEditError(string Field, string Key);

public sealed record OrderEditHistory(int OrderN, IReadOnlyList<OrderEditRevisionView> Revisions);
public sealed record OrderEditRevisionView(OrderRevision Revision, string ActorName, IReadOnlyList<OrderItem> Before, IReadOnlyList<OrderItem> After);
