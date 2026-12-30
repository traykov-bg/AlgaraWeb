using System.ComponentModel.DataAnnotations;
using Algara.Data.Models;
using Algara.Web.Services.Cart;
using Algara.Web.Services.Checkout;
using Algara.Web.Services.Shipping;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.ModelBinding.Validation;
namespace Algara.Web.ViewModels.Admin;

public sealed class StaffOrderForm
{
    public const string AgreementRequired = "Потвърдете, че данните и сумата са съгласувани с клиента.";

    [Required, StringLength(20)] public string Channel { get; set; } = "Phone";
    [Range(1, int.MaxValue, ErrorMessage = "Изберете контрагент от резултатите от търсенето.")] public int PartnerN { get; set; }
    [BindNever, ValidateNever] public InquiryOrderCustomer? InquiryCustomer { get; set; }
    public int? InquiryN { get; set; }
    public int? InquiryOfferN { get; set; }
    public string? InquiryVersion { get; set; }
    [BindNever, ValidateNever] public List<AgreedOfferLine> AgreedLines { get; set; } = [];
    [BindNever, ValidateNever] public List<AgreedService> AgreedServices { get; set; } = [];
    [MaxLength(20)] public List<AgreedService> Services { get; set; } = [];
    public bool Storefront { get; set; }
    [Range(1, int.MaxValue)] public int? CopiedFromOrderN { get; set; }
    public int? CustomerUserN { get; set; }
    [Range(0, 1000000)] public int ScrollY { get; set; }
    [BindNever, ValidateNever] public int ActiveAccountCount { get; set; }
    [Required, StringLength(121)] public string ContactName { get; set; } = "";
    [EmailAddress, StringLength(256)] public string? Email { get; set; }
    [Required, Phone, StringLength(20)] public string Phone { get; set; } = "";
    [Required, StringLength(500)] public string Reason { get; set; } = "";
    [StringLength(2000)] public string? Comment { get; set; }
    [StringLength(1000)] public string? InvoiceDetails { get; set; }
    public SplitDestination Destination { get; set; } = new();
    [MaxLength(30)] public List<CartEntry> Lines { get; set; } = [];
    [MaxLength(30)] public List<StaffOrderSpecification> Specifications { get; set; } = [];
    [BindNever, ValidateNever] public OrderStock Stock { get; set; } = new();
    [BindNever, ValidateNever] public IReadOnlyDictionary<string, Product> ServiceProducts { get; set; } = new Dictionary<string, Product>();
    [StringLength(10000)] public string? SubmissionToken { get; set; }
    [StringLength(10000)] public string? PreviewToken { get; set; }
    public bool CustomerAgreed { get; set; }
    [StringLength(100)] public string? ProductSearch { get; set; }
    [StringLength(100)] public string? PartnerSearch { get; set; }
    [BindNever, ValidateNever] public CartSnapshot Cart { get; set; } = new();
    [BindNever, ValidateNever] public DeliveryQuote? Quote { get; set; }
    [BindNever, ValidateNever] public bool BankRequired { get; set; }
    [BindNever, ValidateNever] public bool StorePos { get; set; }
    [BindNever, ValidateNever] public string? Error { get; set; }
    [BindNever, ValidateNever] public Partner? Partner { get; set; }
    [BindNever, ValidateNever] public List<Partner> Partners { get; set; } = [];
    [BindNever, ValidateNever] public List<Product> Products { get; set; } = [];
    [BindNever, ValidateNever] public List<StaffOrderCustomer> Customers { get; set; } = [];
    [BindNever, ValidateNever] public IReadOnlyList<int> EnabledCouriers { get; set; } = [];
    [BindNever, ValidateNever] public bool AllowOwnTransport { get; set; }
    [BindNever, ValidateNever] public bool CanOfferFallback { get; set; }
    [BindNever, ValidateNever] public bool EcontSandbox { get; set; }

    public void ChangePartner(int partnerN)
    {
        if (Storefront && PartnerN > 0 && PartnerN != partnerN)
        {
            ContactName = Phone = "";
            Email = null;
            InvoiceDetails = null;
            Destination = new() { Method = Destination.Method };
        }
        PartnerN = partnerN;
        PartnerSearch = null;
        CustomerUserN = null;
        PreviewToken = null;
        CustomerAgreed = false;
    }

    // Guest inquiry details are private. Only an explicit choice can grant an account access to the order.
    public void DefaultSingleCustomer(IReadOnlyList<int> activeIds)
    {
        if (!InquiryN.HasValue && activeIds.Count == 1) CustomerUserN ??= activeIds[0];
    }

    public void FillSelectedContact()
    {
        if (InquiryN.HasValue || Customers.SingleOrDefault(c => c.N == CustomerUserN) is not { } selected) return;
        ContactName = selected.ContactName ?? "";
        Phone = selected.Phone ?? "";
        Email = selected.Email;
    }

    // Intermediate commands may run with empty required fields. Keep failed conversions
    // so an invalid service price never reappears as a valid free service.
    public void RefreshDraftState(ModelStateDictionary state, int? removedLine = null, int? removedService = null)
    {
        var invalid = new List<(string Key, string Text, string Error)>();
        void Preserve(string collection, string field, int count, int? removed, string error)
        {
            for (var i = 0; i < count; i++)
            {
                var previous = removed.HasValue && i >= removed.Value ? i + 1 : i;
                var entry = state[$"{collection}[{previous}].{field}"];
                if (entry?.Errors.Count > 0) invalid.Add(($"{collection}[{i}].{field}", entry.AttemptedValue ?? "", error));
            }
        }
        Preserve(nameof(Services), nameof(AgreedService.Amount), Services.Count, removedService, "Invalid price.");
        Preserve(nameof(Lines), nameof(CartEntry.Quantity), Lines.Count, removedLine, "Въведете количество от 1 до 99 броя.");
        state.Clear();
        foreach (var field in invalid)
        {
            state.SetModelValue(field.Key, new ValueProviderResult(field.Text));
            state.AddModelError(field.Key, field.Error);
        }
    }
}
public sealed class StaffOrderSpecification
{
    public bool IndividualManufacture { get; set; }
    [StringLength(6000)] public string? Comment { get; set; }
}
public sealed record StaffOrderCustomer(int N, string Name, string? ContactName = null, string? Phone = null, string? Email = null);
