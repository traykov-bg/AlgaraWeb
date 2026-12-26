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
        return null;
    }
}

public sealed partial class PaymentService
{
    private IQueryable<Invoice> StandaloneInvoices(int companyN) =>
        db.StandaloneInvoices.AsNoTracking().Select(s => s.Invoice).Where(i =>
            i.CompanyN == companyN && i.Direction == DocumentDirection.Outgoing && i.InvoiceTypeN == InvoiceType.Sale &&
            i.Status == "Issued" && !i.Receipts.Any());

    private static IQueryable<StandalonePaymentRow> PaymentRows(IQueryable<Invoice> query) =>
        query.Select(i => new StandalonePaymentRow(i.N, i.CompanyN, i.Number, i.InvoiceDate, i.DueOn,
            i.TotalAmount, i.PayType, i.PaymentMethod, i.PartnerSnapshot) { DebitedAmount = i.Standalone!.DebitedAmount });

    private Task<List<PaymentMethod>> StandaloneMethodsAsync(CancellationToken ct) =>
        db.PaymentMethods.AsNoTracking().Where(m => m.IsActive).OrderBy(m => m.N).ToListAsync(ct);

    private async Task LoadStandaloneHistoryAsync(List<StandalonePaymentRow> rows, CancellationToken ct)
    {
        if (rows.Count == 0) return;
        var numbers = rows.Select(r => r.InvoiceN).ToArray();
        var history = await db.StandalonePayments.AsNoTracking().Where(p => numbers.Contains(p.InvoiceN))
            .OrderByDescending(p => p.PaidOn).ThenByDescending(p => p.N).ToListAsync(ct);
        var byInvoice = history.ToLookup(p => p.InvoiceN);
        foreach (var row in rows) row.History = byInvoice[row.InvoiceN].ToArray();
    }

    public async Task<StandalonePaymentReport?> StandaloneReportAsync(string? search, int page, int pageSize, CancellationToken ct)
    {
        if (await new SalesQueries(db, clock).CompanyAsync(ct) is not { } company) return null;
        var query = StandaloneInvoices(company.N);
        search = search?.Trim().TrimStart('№', '#', ' ');
        if (search?.Length > 120) search = search[..120];
        var filters = new Dictionary<string, string>();
        if (!string.IsNullOrEmpty(search))
        {
            filters["search"] = search;
            if (search.Length == 10 && search.All(char.IsAsciiDigit))
                query = query.Where(i => i.Number == search);
            else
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
