using System.Security.Claims;
using System.Text.Json;
using Algara.Data.Models;
using Algara.Identity.Authorization;
using Algara.Web.ViewModels.Admin;
using Microsoft.EntityFrameworkCore;

namespace Algara.Web.Services.Warehouse;

public sealed partial class WarehousePostingService
{
    private sealed record UndoHandoverAudit(Guid SubmissionId, string Reason, int OrderN);

    public Task<(int DocumentN, string? Error)> CancelHandoverAsync(HandoverCancellationRequest request,
        string reason, ClaimsPrincipal actor, CancellationToken ct) =>
        WriteAsync(request.CompanyN, actor, ct, async p =>
        {
            reason = reason.Trim();
            if (request.SubmissionId == Guid.Empty || reason.Length is < 1 or > 250 ||
                reason.Any(c => char.IsControl(c) && c is not ('\n' or '\r')))
                throw new Rejected("Въведете основание за анулирането до 250 знака.");

            var receipt = await db.Documents.Include(d => d.Items).SingleOrDefaultAsync(d =>
                d.N == request.DocumentN && d.Store.Partner.CompanyPartnerN == p.Company.N &&
                d.DocumentTypeN == DocumentType.Receipt && d.Direction == DocumentDirection.Outgoing && d.OrderN != null, ct)
                ?? throw new Rejected(Stale);
            var orderN = receipt.OrderN!.Value;
            var audit = new UndoHandoverAudit(request.SubmissionId, reason, orderN);
            if (receipt.IsCancelled)
            {
                var previous = await db.DocumentHistory.Where(h => h.DocumentN == receipt.N &&
                    h.Action == "HandoverCancelled" && h.ActorId == p.ActorId).Select(h => h.Details).SingleOrDefaultAsync(ct);
                if (previous == null || JsonSerializer.Deserialize<UndoHandoverAudit>(previous) != audit)
                    throw new Rejected(Reused);
                return receipt;
            }

            var form = await new SalesQueries(db, clock).HandoverCancellationAsync(request.DocumentN, ct);
            if (form == null || form.Today != p.Today || form.CompanyN != p.Company.N ||
                form.Blocked != null || SalesQueries.HandoverCancellationFingerprint(form) != request.Fingerprint)
                throw new Rejected(form?.Blocked ?? Stale);
            var order = await db.Orders.Include(o => o.OrderItems).SingleAsync(o => o.N == orderN, ct);
            var goods = receipt.Items.Where(i => !i.IsService).ToList();
            var ids = goods.Select(i => i.ProductN).Distinct().ToArray();
            var stocks = await db.StoreStocks.Where(s => s.StoreN == receipt.StoreN && ids.Contains(s.ProductN))
                .ToDictionaryAsync(s => (s.ProductN, s.VariantN), ct);

            // The totals trigger must see the cancelled header before any line is removed.
            receipt.IsCancelled = true;
            receipt.UpdateById = p.ActorId;
            Record(p, receipt, "HandoverCancelled", audit);
            await db.SaveChangesAsync(ct);

            order.Status = OrderStatus.Confirmed;
            order.DeliveredOn = null;
            order.PaymentDueOn = null;
            var oldWaybill = order.WaybillNumber;
            order.WaybillNumber = null;
            order.RecordUpdate(p.ActorId, p.Now);
            foreach (var line in goods)
            {
                if (!stocks.TryGetValue((line.ProductN, line.VariantN), out var stock) ||
                    (long)stock.Quantity - line.Quantity > 1_000_000)
                    throw new Rejected(Stale);
                // Restore the exact amount withdrawn, including fractional cents.
                stock.Quantity -= line.Quantity;
                stock.StockValue -= line.StockValue!.Value;
                var error = await WarehouseReservations.ReserveAsync(db, stock, line.OrderItemN!.Value,
                    line.Units, p.ActorId, p.Now, ct);
                if (error != null) throw new Rejected(error);
            }
            db.Set<OrderEvent>().Add(new OrderEvent
            {
                OrderN = orderN, ActorId = p.ActorId, OccurredAtUtc = p.Now, Status = order.Status,
                Action = "HandoverCancelled", Details = JsonSerializer.Serialize(new
                {
                    receipt.N, receipt.Number, receipt.StoreN, receipt.TotalAmount, audit.Reason, audit.SubmissionId,
                    PreviousStatus = form.Order.Status, PreviousWaybill = oldWaybill
                })
            });
            db.DocumentItems.RemoveRange(receipt.Items.ToArray());
            await db.SaveChangesAsync(ct);
            await db.Entry(receipt).ReloadAsync(ct);
            if (!receipt.IsCancelled || receipt.TotalAmount != form.Receipt.TotalAmount ||
                receipt.NetAmount != form.Receipt.NetAmount || receipt.VatAmount != form.Receipt.VatAmount ||
                await db.DocumentItems.AnyAsync(i => i.DocumentN == receipt.N, ct))
                throw new Rejected(Stale);
            return receipt;
        }, orders: true, salePermission: PermissionCatalog.Payments.Correct, requireChangeStatus: true);
}
