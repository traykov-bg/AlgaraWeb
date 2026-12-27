using System.Security.Claims;
using System.Text.Json;
using Algara.Data.Models;
using Algara.Identity.Authorization;
using Algara.Web.Services.Warehouse;
using Microsoft.EntityFrameworkCore;

namespace Algara.Web.Services.Payments;

public sealed partial class PaymentService
{
    public Task<string?> UndoCorrectionAsync(int n, long paymentN, string version, Guid submissionId,
        string? reason, bool confirmUndo, ClaimsPrincipal actor, CancellationToken ct) =>
        WriteAsync(actor, PermissionCatalog.Payments.Correct, async () =>
        {
            if (!await CanViewPaymentsAsync(actor, ct)) return "Нямате право за преглед. / Permission denied.";
            if (!confirmUndo || string.IsNullOrWhiteSpace(reason) || reason.Length > 900)
                return "Посочете причина и потвърдете отмяната. / Enter a reason and confirm the cancellation.";
            if (submissionId == Guid.Empty || paymentN <= 0)
                return "Невалидна заявка. / Invalid submission.";

            var actorId = actor.FindFirstValue(ClaimTypes.NameIdentifier)!;
            var order = await db.Orders.Include(o => o.Payments).SingleOrDefaultAsync(o => o.N == n, ct);
            var change = order?.Payments.SingleOrDefault(p => p.N == paymentN);
            if (order == null || change?.Kind != PaymentEntryKind.Correction)
                return "Изберете корекция по тази поръчка. / Select a correction on this order.";

            var previous = await db.OrderPayments.SingleOrDefaultAsync(p => p.SubmissionId == submissionId, ct);
            if (previous != null)
                return previous.OrderN == n && previous.ActorId == actorId && previous.ReversesN == paymentN &&
                    previous.Kind == PaymentEntryKind.Correction && previous.Amount == -change.Amount
                    ? null : "Невалиден идентификатор. / Invalid submission.";
            if (Convert.ToBase64String(order.RowVersion) != version)
                return "Поръчката е променена. Презаредете. / Order changed. Reload the page.";

            var source = PaymentRules.UndoSource(order, change, order.Payments.Sum(p => p.Amount),
                PaymentRules.AppliedAmounts(order.Payments));
            if (source == null)
                return "Корекцията вече е отменена или сумата не е налична. / Correction cancelled or amount unavailable.";
            if (change.Amount > 0 && source.SettlementDocumentN is int targetN)
            {
                var papers = await PaymentSettlementRules.ForOrderAsync(db, order, ct);
                if (!papers.Any(s => s.DocumentN == targetN && s.Credit && !s.NeedsReview && s.Remaining >= change.Amount))
                    return "Сумата по кредитната разписка вече е използвана. / Credit receipt balance already used.";
            }
            if (await FrozenCorrectionAsync(change, source, ct))
                return "Корекцията засяга приключен отчет. Проверете документите. / Correction affects a closed report.";

            var now = clock.GetUtcNow().UtcDateTime;
            var undo = new OrderPayment
            {
                OrderN = n, SubmissionId = submissionId, Kind = PaymentEntryKind.Correction,
                Amount = -change.Amount, ReversesN = paymentN, SettlementDocumentN = change.SettlementDocumentN,
                MethodN = change.MethodN,
                MethodName = change.MethodName, Location = change.Location,
                PaidOn = OrderTime.Day(now), RecordedAtUtc = now, ActorId = actorId,
                ActorName = actor.Identity?.Name ?? actorId, Note = $"Отмяна на корекция №{paymentN} · {reason.Trim()}"
            };
            db.OrderPayments.Add(undo);
            AdvanceOrderVersion(db.Entry(order));
            db.Set<OrderEvent>().Add(new OrderEvent
            {
                OrderN = n, Action = "PaymentRecorded", ActorId = actorId, OccurredAtUtc = now, Status = order.Status,
                Details = JsonSerializer.Serialize(new { undo.Kind, undo.SubmissionId, UndoCorrectionN = paymentN, undo.Amount })
            });
            return null;
        }, ct);

    private async Task<bool> FrozenCorrectionAsync(OrderPayment change, OrderPayment source, CancellationToken ct)
    {
        var links = db.SalesReportSources.Where(s => s.OrderN == change.OrderN);
        if (await links.AnyAsync(s => s.PaymentN == change.N, ct)) return true;

        // A later ledger correction on an already handed-over sale is not a deposit adjustment.
        var afterHandover = await db.ActiveDocuments.AnyAsync(d => d.OrderN == change.OrderN &&
            d.DocumentTypeN == DocumentType.Receipt && d.Direction == DocumentDirection.Outgoing &&
            (change.RecordedAtUtc > (d.OriginalCreatedAtUtc ?? d.CreatedAtUtc) ||
             change.SubmissionId == (d.OriginalSubmissionId ?? d.SubmissionId) ||
             change.PaidOn > (d.OriginalCreatedAtUtc.HasValue ? d.PostedOn : d.DocumentDate)), ct);
        if (afterHandover) return false;

        var month = new DateOnly(change.PaidOn.Year, change.PaidOn.Month, 1);
        var companyN = await WarehouseCutover.ActiveCompanyAsync(db, ct);
        var receiptN = source.Kind == PaymentEntryKind.Refund ? source.ReversesN : source.N;
        return await links.AnyAsync(s => s.PaymentN == receiptN && s.Kind == "Deduction", ct) ||
            await db.SalesReports.AnyAsync(r => !r.IsSingle && r.Period == month &&
                (r.CompanyN == companyN || links.Any(s => s.Report.CompanyN == r.CompanyN)), ct);
    }
}
