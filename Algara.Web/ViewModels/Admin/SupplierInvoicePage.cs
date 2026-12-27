using Algara.Data.Models;
using Algara.Web.Services.Inquiries;
using Microsoft.AspNetCore.Mvc;

namespace Algara.Web.ViewModels.Admin;

public sealed class SupplierInvoiceInput
{
    public Guid SubmissionId { get; set; }
    public int CompanyN { get; set; }
    public int SupplierN { get; set; }
    public int TypeN { get; set; } = InvoiceType.Sale;
    public int? SourceN { get; set; }
    public int? ReturnN { get; set; }
    public bool Expense { get; set; }
    public string? Number { get; set; }
    public DateOnly? Date { get; set; }
    public DateOnly? DueOn { get; set; }
    public string? Reason { get; set; }
    [ModelBinder(typeof(InquiryPriceBinder))] public decimal? Gross { get; set; }
    public List<SupplierInvoiceRowInput> Rows { get; set; } = [];
}

public sealed class SupplierInvoiceRowInput
{
    public int N { get; set; } // Delivery item or source invoice item. Zero for new expenses.
    public int? Quantity { get; set; }
    public string? Name { get; set; }
    [ModelBinder(typeof(InquiryPriceBinder))] public decimal? Net { get; set; }
    public int Rate { get; set; } = 20;
}

public sealed record SupplierChoice(int N, string Name);
public sealed record SupplierDeliveryChoice(int N, string Number, DateOnly Date, string Store, int Remaining, decimal Total);
public sealed record SupplierInvoiceSource(int N, string Name, int? DeliveryN, string? Number,
    string? Store, int Quantity, int Remaining, decimal Net, decimal Vat, decimal Rate, decimal PreviousNet, decimal PreviousVat)
{
    public int Returned { get; init; }
}
public sealed record SupplierBalanceRow(int? DeliveryN, string Name, decimal Amount, decimal Adjustment, decimal Paid,
    decimal Change, int? Remaining)
{
    public decimal Due => Amount + Adjustment + Change - Paid;
}
public sealed record SupplierInvoiceLink(int N, int TypeN, string Number, bool IsSupplierNumber, DateOnly Date,
    string Supplier, decimal Total, bool Expense, int? SourceN);

public sealed class SupplierInvoiceRegister
{
    public string? Q { get; set; }
    public int? TypeN { get; set; }
    public int Page { get; set; }
    public int Pages { get; set; }
    public int Count { get; set; }
    public List<SupplierInvoiceLink> Items { get; set; } = [];
}

public sealed class SupplierInvoicePage
{
    public SupplierInvoiceInput Input { get; set; } = new();
    public string Company { get; set; } = "";
    public string Supplier { get; set; } = "";
    public DateOnly Today { get; set; }
    public string? Error { get; set; }
    public long LastNumber { get; set; }
    public int? DuplicateN { get; set; }
    public List<SupplierChoice> Suppliers { get; set; } = [];
    public List<SupplierDeliveryChoice> Deliveries { get; set; } = [];
    public List<int> Selected { get; set; } = [];
    public List<SupplierInvoiceSource> Sources { get; set; } = [];
    public List<SupplierBalanceRow> Balances { get; set; } = [];
    public SupplierInvoiceLink? Original { get; set; }
    public List<SupplierInvoiceLink> Notes { get; set; } = [];
    public List<SupplierReturnLink> Returns { get; set; } = [];
    public string? ReturnNumber { get; set; }
    public Invoice Invoice { get; set; } = new();
    public List<PaymentMethod> Methods { get; set; } = [];
    public List<SupplierPayment> Payments { get; set; } = [];
    public string Token { get; set; } = "";
}
