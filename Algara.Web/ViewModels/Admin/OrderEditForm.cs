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
    public OrderEditDetails Details { get; set; } = new();
    [StringLength(1000)] public string Reason { get; set; } = "";
    public bool CustomerAgreed { get; set; }
    [BindNever, ValidateNever] public Order Order { get; set; } = null!;
    internal string? PreviewPayment { get; set; }
    [BindNever, ValidateNever] public decimal? PreviewTotal { get; set; }
    [BindNever, ValidateNever] public Services.Checkout.LeadEstimate? PreviewTiming { get; set; }
    [BindNever, ValidateNever] public decimal Paid { get; set; }
    [BindNever, ValidateNever] public decimal DepositShortfall { get; set; }
    [BindNever, ValidateNever] public bool CanViewPayments { get; set; }
    [BindNever, ValidateNever] public bool CourierDelivery { get; set; }
    [BindNever, ValidateNever] public bool Pickup { get; set; }
    [BindNever, ValidateNever] public IReadOnlyList<int> EnabledCouriers { get; set; } = [];
    [BindNever, ValidateNever] public bool AllowOwnTransport { get; set; }
    [BindNever, ValidateNever] public IReadOnlyDictionary<string, Product> Services { get; set; } = new Dictionary<string, Product>();
}

public sealed class OrderEditDetails
{
    [StringLength(121)] public string? ContactName { get; set; }
    [Phone, StringLength(20)] public string? Phone { get; set; }
    [EmailAddress, StringLength(256)] public string? Email { get; set; }
    [StringLength(1000)] public string? InvoiceDetails { get; set; }
    [StringLength(2000)] public string? Comment { get; set; }
    public SplitDestination Destination { get; set; } = new();

    public static OrderEditDetails FromOrder(Order order) => new()
    {
        ContactName = order.ContactName, Phone = order.ContactPhone, Email = order.ContactEmail,
        InvoiceDetails = order.InvoiceDetails, Comment = order.Comment,
        Destination = Services.Checkout.OrderSplitService.ReadDestination(order.DeliverySnapshot)
    };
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
    public bool IndividualManufacture { get; set; }
    [BindNever, ValidateNever] public bool ManufactureRequired { get; set; }
    [BindNever, ValidateNever] public int? Available { get; set; }
    [BindNever, ValidateNever] public bool AllowsBackorder { get; set; }
}

public sealed record OrderEditError(string Field, string Key);

public sealed record OrderEditHistory(int OrderN, IReadOnlyList<OrderEditRevisionView> Revisions);
public sealed record OrderEditSnapshot(IReadOnlyList<OrderItem> Lines, OrderEditDetails? Details);
public sealed record OrderEditRevisionView(OrderRevision Revision, string ActorName, OrderEditSnapshot Before, OrderEditSnapshot After);
