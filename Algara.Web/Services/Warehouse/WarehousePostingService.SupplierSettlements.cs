using System.Security.Claims;
using System.Text.Json;
using Algara.Data.Models;
using Algara.Identity.Authorization;
using Algara.Web.ViewModels.Admin;
using Microsoft.EntityFrameworkCore;

namespace Algara.Web.Services.Warehouse;

public sealed partial class WarehousePostingService
{
    public Task<(int N, string? Error)> SettleSupplierAsync(SupplierSettlementInput input, string fingerprint,
        ClaimsPrincipal actor, CancellationToken ct) =>
        WriteCoreAsync(input.CompanyN, actor, ct, async p =>
        {
            // A successful retry must still work when the first request closed the balance.
            var cash = await db.SupplierPayments.AsNoTracking().SingleOrDefaultAsync(x => x.SubmissionId == input.SubmissionId, ct);
            var offset = await db.SupplierOffsets.AsNoTracking().SingleOrDefaultAsync(x => x.SubmissionId == input.SubmissionId, ct);
            var queries = new SupplierSettlementQueries(db, clock);
            var page = await queries.FormAsync(input, false, ct) ?? throw new Rejected(Stale);
            if (cash != null || offset != null)
            {
                if (cash != null && (input.Offset || cash.ActorId != p.ActorId || cash.DocumentN != input.DeliveryN ||
                        cash.InvoiceN != input.InvoiceN || cash.Amount != -input.Amount || cash.PaidOn != input.PaidOn ||
                        cash.Amount >= 0 || cash.MethodN != input.MethodN || cash.Note != input.Note?.Trim()) ||
                    offset != null && (!input.Offset || offset.ActorId != p.ActorId || offset.DocumentN != input.DeliveryN ||
                        offset.InvoiceN != input.InvoiceN || offset.Amount != input.Amount || offset.PaidOn != input.PaidOn ||
                        offset.Note != input.Note?.Trim() || input.Target != (offset.TargetDocumentN.HasValue
                            ? "D:" + offset.TargetDocumentN : "I:" + offset.TargetInvoiceN)))
                    throw new Rejected(Reused);
                return page.Source;
            }
            if (page.Error != null) throw new Rejected(page.Error);
            if (SupplierSettlementQueries.Fingerprint(page) != fingerprint) throw new Rejected(Stale);

            var detail = JsonSerializer.Serialize(new
            {
                input.SubmissionId, input.Amount, input.PaidOn, input.MethodN, input.DeliveryN, input.InvoiceN, input.Target,
                Before = page.Source.Balance, After = page.Source.Balance + input.Amount,
                TargetBefore = page.Target?.Balance, TargetAfter = page.Target?.Balance - input.Amount
            });
            void Audit(WarehouseBill bill, string action)
            {
                if (bill.IsExpense)
                    db.Set<InvoiceHistory>().Add(new InvoiceHistory
                    {
                        InvoiceN = bill.N, ActorId = p.ActorId, ActorName = p.ActorName,
                        CreatedAtUtc = p.Now, Action = action, Details = detail
                    });
                else
                    db.Set<DocumentHistory>().Add(new DocumentHistory
                    {
                        DocumentN = bill.N, ActorId = p.ActorId, ActorName = p.ActorName,
                        CreatedAtUtc = p.Now, Action = action, Details = detail
                    });
            }

            if (input.Offset)
            {
                var target = page.Target!;
                db.SupplierOffsets.Add(new SupplierOffset
                {
                    SubmissionId = input.SubmissionId, DocumentN = input.DeliveryN, InvoiceN = input.InvoiceN,
                    TargetDocumentN = target.IsExpense ? null : target.N, TargetInvoiceN = target.IsExpense ? target.N : null,
                    Amount = input.Amount, PaidOn = input.PaidOn!.Value, Note = input.Note?.Trim(),
                    CreatedAtUtc = p.Now, ActorId = p.ActorId, ActorName = p.ActorName
                });
                Audit(page.Source, "SupplierOffsetSource");
                Audit(target, "SupplierOffsetTarget");
            }
            else
            {
                db.SupplierPayments.Add(new SupplierPayment
                {
                    SubmissionId = input.SubmissionId, DocumentN = input.DeliveryN, InvoiceN = input.InvoiceN,
                    Amount = -input.Amount, PaidOn = input.PaidOn!.Value, Note = input.Note?.Trim(),
                    MethodN = input.MethodN!.Value, MethodName = page.Method!,
                    CreatedAtUtc = p.Now, ActorId = p.ActorId, ActorName = p.ActorName
                });
                Audit(page.Source, "SupplierRefund");
            }
            return page.Source;
        }, bill => bill.N, PermissionCatalog.Suppliers.Settle);
}
