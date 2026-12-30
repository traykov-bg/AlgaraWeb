using System.Security.Claims;
using System.Text.Json;
using Algara.Data.Models;
using Algara.Identity.Authorization;
using Algara.Web.Services.Warehouse;
using Algara.Web.ViewModels.Admin;
using Microsoft.EntityFrameworkCore;

namespace Algara.Web.Services.Payments;

public sealed record StandalonePaymentTicket(Guid SubmissionId, string Actor, int InvoiceN, string Number, string Fingerprint);
public sealed record StandalonePaymentInput(decimal Amount, int MethodN, DateOnly PaidOn, string Location, string? Note)
{
    public bool Matches(StandalonePayment payment) => payment.Amount == Amount && payment.MethodN == MethodN &&
        payment.PaidOn == PaidOn && payment.Location == Location && payment.Note == Note;

    public string? Error(StandalonePaymentRow row, DateOnly today)
    {
        if (!PaymentRules.Money(Amount) || Amount > row.Due)
            return "Въведете положителна сума до остатъка по фактурата.";
        if (PaidOn < row.InvoiceDate || PaidOn > today)
            return "Датата на плащането трябва да е от издаването на фактурата до днес.";
        if (string.IsNullOrWhiteSpace(Location) || Location.Length > 200 || Note?.Length > 1000)
            return "Проверете мястото и бележката към плащането.";
        return CashReceiptRules.Error(MethodN, Amount, row.AdjustedTotal);
    }
}

public sealed partial class PaymentService
{
    private IQueryable<Invoice> StandaloneInvoices(int companyN, string? exactNumber = null) =>
        PayableStandaloneInvoices(db.StandaloneInvoices.AsNoTracking(), db.InvoiceCancellations, companyN, exactNumber);

    public static IQueryable<Invoice> PayableStandaloneInvoices(IQueryable<StandaloneInvoice> rows,
        IQueryable<InvoiceCancellation> cancellations, int companyN, string? exactNumber = null)
    {
        var active = rows.Where(s => s.Invoice.CompanyN == companyN && s.Invoice.Direction == DocumentDirection.Outgoing &&
            s.Invoice.InvoiceTypeN == InvoiceType.Sale && s.Invoice.Status == "Issued" && !s.Invoice.Receipts.Any());
        if (exactNumber != null)
        {
            // Payment history links use the number printed when the money was received.
            // A cancelled duplicate has no replacement and must never redirect to the retained invoice.
            var ledgers = cancellations.Where(c => c.ReplacementN.HasValue && c.Invoice.CompanyN == companyN &&
                    c.Invoice.Number == exactNumber && c.Invoice.Status == "Cancelled" && c.Invoice.Standalone != null)
                .Select(c => c.Invoice.Standalone!.LedgerN ?? c.InvoiceN);
            active = active.Where(s => s.Invoice.Number == exactNumber ||
                s.LedgerN.HasValue && ledgers.Contains(s.LedgerN.Value));
        }
        return active.Select(s => s.Invoice);
    }

    private static IQueryable<StandalonePaymentRow> PaymentRows(IQueryable<Invoice> query) =>
        query.Select(i => new StandalonePaymentRow(i.N, i.CompanyN, i.Number, i.InvoiceDate, i.DueOn,
            i.TotalAmount, i.PayType, i.PaymentMethod, i.PartnerSnapshot)
            { DebitedAmount = i.Standalone!.DebitedAmount, LedgerN = i.Standalone!.LedgerN });

    private Task<List<PaymentMethod>> StandaloneMethodsAsync(CancellationToken ct) =>
        db.PaymentMethods.AsNoTracking().Where(m => m.IsActive).OrderBy(m => m.N).ToListAsync(ct);

    private async Task LoadStandaloneHistoryAsync(List<StandalonePaymentRow> rows, CancellationToken ct)
    {
        if (rows.Count == 0) return;
        // Every replacement points to the first invoice, including after multiple cancellations.
        var ledgers = rows.Select(r => r.LedgerN ?? r.InvoiceN).Distinct().ToArray();
        var history = await db.StandalonePayments.AsNoTracking()
            .Where(p => ledgers.Contains(p.StandaloneInvoice.LedgerN ?? p.InvoiceN))
            .OrderByDescending(p => p.PaidOn).ThenByDescending(p => p.N)
            .Select(p => new { Ledger = p.StandaloneInvoice.LedgerN ?? p.InvoiceN, Payment = p }).ToListAsync(ct);
        var byLedger = history.ToLookup(p => p.Ledger, p => p.Payment);
        foreach (var row in rows) row.History = byLedger[row.LedgerN ?? row.InvoiceN].ToArray();
    }

    public async Task<StandalonePaymentReport?> StandaloneReportAsync(string? search, int page, int pageSize, CancellationToken ct)
    {
        if (await new SalesQueries(db, clock).CompanyAsync(ct) is not { } company) return null;
        search = search?.Trim().TrimStart('№', '#', ' ');
        if (search?.Length > 120) search = search[..120];
        var exact = search?.Length == 10 && search.All(char.IsAsciiDigit);
        var query = StandaloneInvoices(company.N, exact ? search : null);
        var filters = new Dictionary<string, string>();
        if (!string.IsNullOrEmpty(search))
        {
            filters["search"] = search;
            if (!exact)
            {
                // Use the billing identity as printed, including escaped Cyrillic characters.
                var matches = db.Database.SqlQuery<int>($"""
                    SELECT i.N AS [Value] FROM [Invoices] AS i
                    WHERE i.CompanyN = {company.N} AND
                    (CHARINDEX({search}, JSON_VALUE(i.PartnerSnapshot, '$.Name') COLLATE Cyrillic_General_CI_AS) > 0
                    OR CHARINDEX({search}, JSON_VALUE(i.PartnerSnapshot, '$.RegistrationNumber')) > 0)
                    """);
                query = query.Where(i => i.Number.Contains(search) || matches.Contains(i.N));
            }
        }

        pageSize = ReportPager.Normalize(pageSize);
        var count = await query.CountAsync(ct);
        var pages = ReportPager.PageCount(count, pageSize);
        page = Math.Clamp(page, 1, pages);
        var rows = await PaymentRows(query.OrderByDescending(i => i.InvoiceDate).ThenByDescending(i => i.N)
            .Skip((page - 1) * pageSize).Take(pageSize)).ToListAsync(ct);
        await LoadStandaloneHistoryAsync(rows, ct);
        return new(search, PaymentRules.Today(clock), new("Standalone", page, pages, count, pageSize, filters),
            rows, await StandaloneMethodsAsync(ct));
    }

    public Task<string?> RecordStandaloneAsync(StandalonePaymentTicket ticket, StandalonePaymentInput input,
        ClaimsPrincipal actor, CancellationToken ct) =>
        WriteAsync(actor, PermissionCatalog.Payments.Record, async () =>
        {
            const string stale = "Фактурата, плащанията или начините на плащане са променени. Проверете остатъка отново.";
            if (ticket.SubmissionId == Guid.Empty || actor.FindFirstValue(ClaimTypes.NameIdentifier) != ticket.Actor ||
                !await CanViewPaymentsAsync(actor, ct, invoice: true))
                return "Нямате право за запис на това плащане.";
            if (await new SalesQueries(db, clock).CompanyAsync(ct) is not { } company) return stale;
            var row = await PaymentRows(StandaloneInvoices(company.N).Where(i => i.N == ticket.InvoiceN))
                .SingleOrDefaultAsync(ct);
            if (row == null || row.Number != ticket.Number) return stale;

            var previous = await db.StandalonePayments.AsNoTracking()
                .SingleOrDefaultAsync(p => p.SubmissionId == ticket.SubmissionId, ct);
            if (previous != null)
                return previous.InvoiceN == ticket.InvoiceN && previous.ActorId == ticket.Actor && input.Matches(previous)
                    ? null : "Този формуляр вече е използван за друго плащане.";

            await LoadStandaloneHistoryAsync([row], ct);
            var methods = await StandaloneMethodsAsync(ct);
            if (ticket.Fingerprint != row.Fingerprint(methods)) return stale;
            if (input.Error(row, PaymentRules.Today(clock)) is { } problem) return problem;
            var method = methods.SingleOrDefault(m => m.N == input.MethodN);
            if (method == null) return "Изберете активен начин на плащане.";

            var now = clock.GetUtcNow().UtcDateTime;
            var actorName = actor.Identity?.Name ?? ticket.Actor;
            db.StandalonePayments.Add(new StandalonePayment
            {
                SubmissionId = ticket.SubmissionId, InvoiceN = row.InvoiceN, Amount = input.Amount,
                MethodN = method.N, MethodName = method.Name, PaidOn = input.PaidOn, Location = input.Location,
                Note = input.Note, RecordedAtUtc = now, ActorId = ticket.Actor, ActorName = actorName
            });
            db.InvoiceHistory.Add(new InvoiceHistory
            {
                InvoiceN = row.InvoiceN, CreatedAtUtc = now, ActorId = ticket.Actor, ActorName = actorName,
                Action = "PaymentRecorded", Details = JsonSerializer.Serialize(new
                {
                    ticket.SubmissionId, input.Amount, input.PaidOn, method.Name, Remaining = row.Due - input.Amount
                })
            });
            return null;
        }, ct);
}
