using Algara.Data.Models;
using System.ComponentModel.DataAnnotations;

namespace Algara.Web.ViewModels.Admin;

public sealed class CancellationInput
{
    public Guid SubmissionId { get; set; }
    public int CompanyN { get; set; }
    public int InvoiceN { get; set; }
    public string Kind { get; set; } = "client"; // client, data, text, duplicate, operator, amount
    public bool IssuesReplacement => Kind is "client" or "data" or "text";
    public int? RecipientN { get; set; }
    public int? RetainedN { get; set; }
    [StringLength(250)] public string? Grounds { get; set; }
    [StringLength(350)] public string? Reason { get; set; }
    public string? Journal { get; set; } // yes, no, unknown
    public bool Verified { get; set; }

    public static string KindLabel(string kind) => kind switch
    {
        "client" => "Сгрешена фирма",
        "data" => "Грешни данни на същата фирма",
        "text" => "Грешно основание в известието",
        "duplicate" => "Дублиран документ",
        "operator" => "Операторска грешка",
        "amount" => "Последваща промяна на стойността",
        _ => "Анулиране"
    };
}

public sealed record CancellationReceipt(int N, string Number, DateOnly Date, int? OrderN, string Store,
    string Recipient, decimal Total, string? NextNumber, int? ReplacementN = null)
{
    public bool IsCancelled { get; init; }
    public bool ReplacementCancelled { get; init; }
}

public sealed record CancellationDocument(int N, int TypeN, string Number, DateOnly Date, InvoiceParty Party,
    decimal Net, decimal Vat, decimal Total, string? Grounds, string? Method, IReadOnlyList<InvoiceItem> Lines)
{
    public int? OrderN { get; init; }
    public long? PaymentN { get; init; }
    public string Title => TypeN switch
    {
        InvoiceType.Advance => "Авансова фактура",
        InvoiceType.Credit => "Кредитно известие",
        InvoiceType.Debit => "Дебитно известие",
        _ => "Фактура"
    };
}

public sealed class CancellationForm
{
    public required CancellationInput Input { get; init; }
    public required CancellationDocument Original { get; init; }
    public required InvoiceParty Issuer { get; init; }
    public DateOnly Today { get; init; }
    public InvoiceParty? Recipient { get; set; }
    public InvoiceParty? CurrentParty { get; set; }
    public bool HasAdvance { get; set; }
    public string? NextNumber { get; set; }
    public List<CancellationReceipt> Receipts { get; init; } = [];
    public List<WarehouseOption> Duplicates { get; init; } = [];
    public List<WarehouseOption> Dependencies { get; init; } = [];
    public bool Standalone { get; init; }
    public bool External { get; init; }
    public bool HasStandalonePayments { get; set; }
    public string? OperatorProblem => !Standalone ? null :
        Receipts.Count > 0 ? "Стоката е предадена по самостоятелната фактура. Проверете свързаната разписка." :
        // Duplicate review displays the balance of the retained invoice.
        HasStandalonePayments || (Input.Kind != "duplicate" && Paid != 0) ? "Проверете плащанията по самостоятелната фактура, преди да я анулирате без замяна." :
        null;
    public decimal? Paid { get; set; }
    public decimal? Due { get; set; }
    public string? Blocked { get; set; }
    public string? Error { get; set; }
    public string? Token { get; set; }
    public string Fingerprint { get; set; } = "";
    internal Invoice Source { get; set; } = null!;
    internal int BillingN { get; set; }
    internal int RecipientN { get; set; }
    internal string? RecipientSnapshot { get; set; }
    internal List<Document> Sources { get; set; } = [];
}

public sealed record CancellationContext(int InvoiceN, bool Cancelled, bool CanCancel, bool HasHistory,
    WarehouseOption? Original = null, WarehouseOption? Replacement = null, WarehouseOption? Retained = null,
    WarehouseOption? OriginalReceipt = null, WarehouseOption? ReplacementReceipt = null);

public sealed record CancellationRecord(CancellationDocument Original, CancellationDocument? Replacement,
    CancellationDocument? Retained, InvoiceParty Issuer, string Reason, string Kind, DateOnly ActedOn,
    string ActorName, bool InJournal, List<CancellationReceipt> Receipts);

public sealed record CancellationHistoryPage(int InvoiceN, List<CancellationRecord> Records);
