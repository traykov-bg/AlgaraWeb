using System.Security.Claims;
using System.Text.Json;
using Algara.Data.Models;
using Algara.Identity.Authorization;
using Algara.Web.ViewModels.Admin;
using Microsoft.EntityFrameworkCore;

namespace Algara.Web.Services.Warehouse;

public sealed partial class WarehousePostingService
{
    public Task<(int InvoiceN, string? Error)> IssueDebitNoteAsync(DebitNoteInput input, string fingerprint,
        ClaimsPrincipal actor, CancellationToken ct) =>
        WriteCoreAsync<Invoice>(input.CompanyN, actor, ct, async p =>
        {
            if (input.SubmissionId == Guid.Empty) throw new Rejected(Stale);
            var prior = await db.Invoices.AsNoTracking().Include(i => i.History)
                .SingleOrDefaultAsync(i => i.SubmissionId == input.SubmissionId, ct);
            if (prior != null)
            {
                if (prior.CompanyN != p.Company.N || prior.ActorId != p.ActorId ||
                    prior.InvoiceTypeN != InvoiceType.Debit || prior.InvoiceNumberN != InvoiceNumber.Issued ||
                    !prior.History.Any(h => h.Action == "DebitNoteIssued" && h.Details != null &&
                        JsonSerializer.Deserialize<IssueAudit>(h.Details)?.Fingerprint == fingerprint))
                    throw new Rejected(Reused);
                return prior;
            }

            var form = await new SalesQueries(db, clock).DebitFormAsync(input, false, ct);
            if (form?.Preview is not { } note || form.Selected is not { } part)
                throw new Rejected(form?.Error ?? form?.Blocked ?? Stale);
            if (note.InvoiceDate != p.Today || DebitNoteRules.Fingerprint(form) != fingerprint)
                throw new Rejected(Stale);
            if (!await db.InvoiceTypes.AnyAsync(t => t.N == InvoiceType.Debit &&
                t.InvoiceNumberN == InvoiceNumber.Issued && t.Direction == DocumentDirection.Outgoing, ct))
                throw new Rejected("Проверете вида и номерацията на дебитните известия.");
            string number;
            try { number = await numbers.AllocateInvoiceAsync(p.Company.N, InvoiceType.Debit, ct: ct); }
            catch (InvalidOperationException) { throw new Rejected("Проверете фирмената номерация на фактурите."); }

            if (note.OrderN is int orderN)
            {
                var order = await db.Orders.SingleAsync(o => o.N == orderN, ct);
                if (order.AmountDue != part.Total || order.DebitedAmount != part.Debited) throw new Rejected(Stale);
                order.DebitedAmount += note.Total;
                order.RecordUpdate(p.ActorId, p.Now);
                db.Set<OrderEvent>().Add(new OrderEvent
                {
                    OrderN = orderN, Status = order.Status, OccurredAtUtc = p.Now, ActorId = p.ActorId,
                    Action = "DebitNoteIssued",
                    Details = JsonSerializer.Serialize(new { Number = number, note.SourceNumber, note.ReceiptNumber,
                        note.Total, note.DueBefore, note.DueAfter, note.Reason, input.SubmissionId })
                });
            }
            else
            {
                var standalone = await db.StandaloneInvoices.SingleAsync(s => s.InvoiceN == note.SourceInvoiceN, ct);
                if (standalone.DebitedAmount != part.Debited) throw new Rejected(Stale);
                standalone.DebitedAmount += note.Total;
            }
            var invoice = DebitNoteRules.Create(note, input.SubmissionId, number, p.ActorId, p.ActorName, p.Now, fingerprint);
            db.Invoices.Add(invoice);
            return invoice;
        }, i => i.N, orders: true, payment: false, salePermission: PermissionCatalog.Payments.Correct, requireChangeStatus: true);
}
