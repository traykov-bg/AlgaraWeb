using System.Security.Cryptography;
using System.Text.Json;
using Algara.Data.Models;

namespace Algara.Web.ViewModels.Admin;

public sealed record StandalonePaymentReport(string? Search, DateOnly Today, ReportPager Pager,
    IReadOnlyList<StandalonePaymentRow> Rows, IReadOnlyList<PaymentMethod> Methods);

public sealed record StandalonePaymentRow(int InvoiceN, int CompanyN, string Number, DateOnly InvoiceDate,
    DateOnly? DueOn, decimal Total, int? ExpectedMethodN, string? ExpectedMethod, string PartnerSnapshot)
{
    public InvoiceParty? Party => JsonSerializer.Deserialize<InvoiceParty>(PartnerSnapshot);
    public IReadOnlyList<StandalonePayment> History { get; set; } = [];
    public decimal Paid => History.Sum(p => p.Amount);
    public decimal DebitedAmount { get; init; }
    public int? LedgerN { get; init; }
    public decimal AdjustedTotal => Total + DebitedAmount;
    public decimal Due => AdjustedTotal - Paid;
    public string? Ticket { get; set; }

    // The invoice, debit notes and its cash receipts determine this balance.
    // Handing over goods or opening a new order must not invalidate a payment.
    public string Fingerprint(IEnumerable<PaymentMethod> methods) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            CompanyN, InvoiceN, LedgerN, Number, InvoiceDate, Total, DebitedAmount, PartnerSnapshot, ExpectedMethodN, ExpectedMethod,
            Payments = History.Select(p => new { p.N, p.Amount }),
            Methods = methods.Select(m => new { m.N, m.Name })
        })));
}
