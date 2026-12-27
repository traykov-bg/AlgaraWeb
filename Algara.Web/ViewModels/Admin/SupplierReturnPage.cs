using Algara.Data.Models;

namespace Algara.Web.ViewModels.Admin;

public sealed class SupplierReturnInput
{
    public Guid SubmissionId { get; set; }
    public int CompanyN { get; set; }
    public int DeliveryN { get; set; }
    public string? Number { get; set; }
    public string? Reason { get; set; }
    public List<SupplierReturnRowInput> Rows { get; set; } = [];
}

public sealed class SupplierReturnRowInput
{
    public int DeliveryItemN { get; set; }
    public int? InvoiceItemN { get; set; }
    public int Quantity { get; set; }
}

public sealed record SupplierReturnLink(int ReturnN, string Number, int InvoiceN, string InvoiceNumber,
    int Quantity, decimal Amount, int? NoteN, string? NoteNumber);

public sealed record SupplierReturnOption(int DeliveryItemN, int? InvoiceItemN, string? InvoiceNumber,
    SupplierInvoiceSource Source, int StockN, int Available, int Reserved, int Limit, decimal StockValue,
    byte[] Version);

public sealed class SupplierReturnPage
{
    public SupplierReturnInput Input { get; set; } = new();
    public string Company { get; set; } = "";
    public string? Error { get; set; }
    public string Token { get; set; } = "";
    public DateOnly Today { get; set; }
    public List<SupplierChoice> Choices { get; set; } = [];
    public Document Delivery { get; set; } = new();
    public Document Receipt { get; set; } = new();
    public List<SupplierReturnOption> Options { get; } = [];
    public List<SupplierReturnLink> Links { get; set; } = [];
    public decimal Paid { get; set; }
    public decimal Due { get; set; }
    public int Unbilled { get; set; }
    public decimal ForNote => Receipt.Items.Where(i => i.SupplierReturn!.InvoiceItemN.HasValue)
        .Sum(i => i.SupplierReturn!.NetAmount + i.SupplierReturn.VatAmount);
}
