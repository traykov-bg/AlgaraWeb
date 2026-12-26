using Algara.Web.Services.Inquiries;
using Microsoft.AspNetCore.Mvc;

namespace Algara.Web.ViewModels.Admin;

public sealed class DebitNoteInput
{
    public Guid SubmissionId { get; set; }
    public int CompanyN { get; set; }
    public int SourceInvoiceN { get; set; }
    public int? ReceiptN { get; set; }
    public DateOnly? TaxDate { get; set; }
    public int? MethodN { get; set; }
    public string? Reason { get; set; }
    public List<DebitLineInput> Lines { get; set; } = [];
}

public sealed class DebitLineInput
{
    public int? SourceInvoiceItemN { get; set; }
    public string? Name { get; set; }
    [ModelBinder(typeof(InquiryPriceBinder))] public decimal? Price { get; set; }
}

public sealed record DebitLink(int N, string Number, DateOnly Date, decimal Total, int? OrderN, int? ReceiptN,
    string? ReceiptNumber);

public sealed record DebitPart(int? ReceiptN, string? ReceiptNumber, int? OrderN, decimal Original,
    decimal Credited, decimal Debited, decimal Paid)
{
    public decimal Total => Original + Debited - Credited;
    public decimal Due => Total - Paid;
}

public sealed record DebitSourceLine(int N, string Name, string? Specification, string Unit, bool IsService,
    int Quantity, int Returned, decimal Amount)
{
    public int? ProductN { get; init; }
    public int? VariantN { get; init; }
    public string? Sku { get; init; }
    public decimal Price => Quantity > 0 ? decimal.Round(Amount / Quantity, 2, MidpointRounding.AwayFromZero) : 0m;
}

public sealed record DebitRow(int? SourceInvoiceItemN, string Name, string? Specification, string Unit,
    bool IsService, int Quantity, decimal PreviousPrice, decimal Price, decimal Net, decimal Vat, decimal Total)
{
    public int? ProductN { get; init; }
    public int? VariantN { get; init; }
    public string? Sku { get; init; }
}

public sealed record DebitNotePreview(int CompanyN, int PartnerN, InvoiceParty Issuer, InvoiceParty Recipient,
    int SourceInvoiceN, string SourceNumber, DateOnly SourceDate, int? ReceiptN, string? ReceiptNumber,
    int? OrderN, DateOnly InvoiceDate, DateOnly TaxDate, string Reason, int MethodN, string PaymentMethod,
    List<DebitRow> Lines, decimal Net, decimal Vat, decimal Total, decimal DueBefore,
    string? Number = null, string? IssuedBy = null)
{
    public decimal DueAfter => DueBefore + Total;
}

public sealed class DebitNoteForm
{
    public required DebitNoteInput Input { get; init; }
    public DateOnly Today { get; init; }
    public DateOnly MinTaxDate { get; set; }
    public string[] PreviousServices { get; set; } = [];
    public string SourceNumber { get; init; } = "";
    public DateOnly SourceDate { get; init; }
    public decimal SourceTotal { get; init; }
    public string Recipient { get; init; } = "";
    public bool IsExternal { get; init; }
    public long? LastNumber { get; init; }
    public List<DebitPart> Parts { get; init; } = [];
    public DebitPart? Selected { get; set; }
    public List<DebitLink> Debits { get; set; } = [];
    public List<DebitSourceLine> Lines { get; set; } = [];
    public List<WarehouseOption> Methods { get; init; } = [];
    public string? Blocked { get; set; }
    public string? Error { get; set; }
    public DebitNotePreview? Preview { get; set; }
    public string? Token { get; set; }
}
