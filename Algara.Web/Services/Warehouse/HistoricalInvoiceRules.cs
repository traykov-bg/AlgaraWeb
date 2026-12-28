using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Algara.Web.ViewModels.Admin;

namespace Algara.Web.Services.Warehouse;

internal sealed record HistoricalTicket(Guid Id, string Actor, int CompanyN, int ReceiptN, int? RecipientN, string Version);
internal sealed record HistoricalRequest(HistoricalTicket Ticket, HistoricalInvoiceInput Input);
internal sealed record HistoricalEvidence(HistoricalInvoicePage Page, DateOnly[] Closed, string Version)
{
    internal bool Matches(HistoricalTicket ticket) =>
        ticket.Id != Guid.Empty && ticket.CompanyN == Page.Draft.CompanyN && ticket.ReceiptN == Page.Draft.Receipt.N &&
        ticket.RecipientN == Page.Draft.RecipientN && ticket.Version == Version;
}

internal sealed record HistoricalDecision(InvoicePreview Sale, DateOnly Period, ExternalSaleInput? External);

internal static class HistoricalInvoiceRules
{
    internal const string Deferred = "HistoricalInvoiceDeferred";
    internal const string Reviewed = "HistoricalInvoiceReviewed";
    internal const string Changed = "Данните по продажбата са променени. Отворете прегледа отново.";

    internal sealed record Deferral(int CompanyN, int ReceiptN, Guid SubmissionId, string Reason, string ActorName);
    internal sealed record Review(int ReceiptN, DateOnly HandoverOn, DateOnly ReceiptDate, DateOnly TaxDate,
        DateOnly Period, string Mode, string Note, bool Proof, bool Terms, string Fingerprint);

    internal static string Hash<T>(T value) => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value)));

    internal static bool ValidNote(string? text) => !string.IsNullOrWhiteSpace(text) && text.Length <= 400;

    private static bool Day(string? value, out DateOnly day) =>
        DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out day);

    internal static (HistoricalDecision? Decision, string? Error) Check(HistoricalEvidence data, HistoricalInvoiceInput input)
    {
        var page = data.Page;
        if (page.Existing != null) return (null, "По разписката вече има фактура.");
        if (page.Problem != null) return (null, page.Problem);
        if (input.Mode is not ("New" or "External") || !input.Proof || !input.Terms || !ValidNote(input.Note))
            return (null, "Потвърдете двете проверки и посочете основание до 400 знака.");
        if (!Day(input.TaxDate, out var tax) || tax < page.HandoverOn || tax > page.Today)
            return (null, "Сверете датата на данъчното събитие от предаването до днес.");
        if (!Day(input.Period + "-01", out var period) || period < new DateOnly(page.HandoverOn.Year, page.HandoverOn.Month, 1) ||
            period > page.Today)
            return (null, "Изберете период от месеца на предаването до текущия месец.");
        var method = page.Draft.Methods.SingleOrDefault(m => m.N == input.MethodN);
        if (method == null) return (null, "Изберете активен начин на плащане.");
        var draft = page.Draft with { HistoricalTaxDate = tax, MethodN = method.N, PaymentMethod = method.Name,
            NoExternalAdvance = page.Draft.NeedsAdvanceCheck };

        if (input.Mode == "External")
        {
            if (!Day(input.InvoiceDate, out var date) || !ExternalSaleRules.TryAmount(input.Amount, out var amount))
                return (null, "Въведете дата и точна сума от оригинала.");
            var external = new ExternalSaleInput(input.Number?.Trim() ?? "", date, amount, method.N,
                draft.NoExternalAdvance, false, new Dictionary<int, string>());
            var (sale, problem) = ExternalSaleRules.Review(new(draft, [], page.Sale, page.Paid), external);
            return sale == null ? (null, problem) : (new(sale, period, external), null);
        }

        if (input.Number != null || input.InvoiceDate != null || input.Amount != null)
            return (null, "Външни данни се въвеждат само при свързване на оригинал.");
        if (data.Closed.Contains(period) || data.Closed.Contains(new DateOnly(page.Today.Year, page.Today.Month, 1)))
            return (null, "Периодът за отчитане или месецът на издаване вече е приключен. Оставете случая за сверка.");
        if (InvoiceIssuance.BlockReason(draft) is string reason) return (null, reason);
        return (new(draft, period, null), null);
    }
}
