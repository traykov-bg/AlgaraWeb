using System.Text.Json;
using Algara.Data.Data;
using Algara.Data.Models;
using Algara.Web.ViewModels.Admin;
using Microsoft.EntityFrameworkCore;

namespace Algara.Web.Services.Warehouse;

internal sealed class OrderIssueException(string message) : Exception(message);

internal static class OrderIssueService
{
    // Production and transfers may also refer to the order. Neither is a customer handover.
    internal static IQueryable<Document> Sales(IQueryable<Document> documents) =>
        documents.Where(d => d.Direction == DocumentDirection.Outgoing &&
            (d.DocumentTypeN == DocumentType.Receipt || d.DocumentTypeN == DocumentType.Credit));

    // Show an estimate only for an unambiguous full reservation. At posting, check the
    // selected store, quantities and reservations again under the warehouse lock.
    internal static async Task<List<HandoverStock>> PreviewAsync(ShopDbContext db, Order order, int companyN, CancellationToken ct)
    {
        var holds = await db.StoreReservations.AsNoTracking().Where(r => r.OrderItem.OrderN == order.N &&
                r.StoreStock.Store.Partner.CompanyPartnerN == companyN && r.StoreStock.Store.Partner.IsActive)
            .Select(r => new { r.OrderItemN, r.Quantity, Stock = r.StoreStock }).ToListAsync(ct);
        if (holds.Select(h => h.Stock.StoreN).Distinct().Count() != 1) return [];
        var result = new List<HandoverStock>();
        foreach (var group in order.OrderItems.Where(i => !i.IsService).GroupBy(i => (i.ProductN, i.VariantN)))
        {
            var rows = holds.Where(h => h.Stock.ProductN == group.Key.ProductN && h.Stock.VariantN == group.Key.VariantN).ToArray();
            if (group.Any(i => !rows.Any(h => h.OrderItemN == i.N && h.Quantity == i.Quantity))) return [];
            var stock = rows[0].Stock;
            var units = group.Sum(i => i.Quantity);
            if (units > stock.ReservedQuantity || stock.Quantity < stock.ReservedQuantity) return [];
            result.Add(new(WarehousePostingService.AgreedItem(group.First()).Name, stock.Quantity, stock.ReservedQuantity, units, units));
        }
        return result;
    }

    // Run under the status change transaction. An internal issue has no customer,
    // sales amount or document counter. Its lines remain the source of valuation.
    internal static async Task WithdrawAsync(ShopDbContext db, Order order, string actorId, string actorName,
        DateTime now, CancellationToken ct)
    {
        if (await WarehouseAvailability.ActiveCompanyAsync(db, ct) is not int companyN ||
            await Sales(db.ActiveDocuments).AnyAsync(d => d.OrderN == order.N, ct) ||
            await db.ActiveDocuments.AnyAsync(d => d.OrderN == order.N && d.DocumentTypeN == DocumentType.OrderIssue, ct))
            throw new OrderIssueException("Проверете предишното предаване на поръчката.");
        var goods = order.OrderItems.Where(i => !i.IsService).OrderBy(i => i.N).ToArray();
        if (goods.Length == 0)
        {
            await WarehouseReservations.ReleaseOrderAsync(db, order, actorId, now, ct);
            return;
        }

        var reserved = await db.StoreReservations.Where(r => r.OrderItem.OrderN == order.N)
            .Select(r => r.StoreStock.StoreN).Distinct().Take(2).ToListAsync(ct);
        var sites = db.Stores.Where(s => s.N != companyN && s.Partner.IsActive &&
            s.Partner.CompanyPartnerN == companyN && s.Partner.Company!.IsActive);
        if (reserved.Count != 0) sites = sites.Where(s => reserved.Contains(s.N));
        else
        {
            // Unreserved finished goods can be dispatched only from an unambiguous store.
            foreach (var group in goods.GroupBy(i => (i.ProductN, i.VariantN)))
            {
                var (productN, variantN) = group.Key;
                var quantity = group.Sum(i => (long)i.Quantity);
                sites = sites.Where(s => s.IncludeInAvailability && db.StoreStocks.Any(p =>
                    p.StoreN == s.N && p.ProductN == productN && p.VariantN == variantN &&
                    p.Quantity - p.ReservedQuantity >= quantity));
            }
        }
        var eligible = await sites.Include(s => s.Partner).ThenInclude(p => p.Company).Take(2).ToListAsync(ct);
        if (eligible.Count != 1 || reserved.Count > 1 || goods.Any(i => i.DeductedQuantity != 0))
            throw new OrderIssueException("Първо съберете резервираните стоки в един активен склад и проверете наличностите.");

        var site = eligible[0].Partner;
        var day = OrderTime.Day(now);
        var issue = new Document
        {
            OrderN = order.N, DocumentTypeN = DocumentType.OrderIssue, StoreN = site.N,
            Number = $"ORDER-{order.N}", Direction = DocumentDirection.Outgoing,
            CreatedById = actorId, CreatedByName = actorName, CreatedAtUtc = now,
            DocumentDate = order.Status == OrderStatus.Delivered ? order.DeliveredOn ?? day : day,
            PostedOn = day, SubmissionId = Guid.NewGuid(),
            IssuerSnapshot = WarehousePostingService.Snapshot(site.Company!, site)
        };
        foreach (var row in goods)
        {
            var line = WarehousePostingService.AgreedItem(row);
            line.UnitPrice = 0;
            line.Discount = 0;
            issue.Items.Add(line);
        }
        try
        {
            await WarehousePostingService.CheckStockCoreAsync(db, issue, companyN, now, ct);
            await WarehouseReservations.ReleaseOrderAsync(db, order, actorId, now, ct);
            WarehousePostingService.WithdrawSale(db, issue);
        }
        catch (WarehousePostingService.Rejected e) { throw new OrderIssueException(e.Message); }
        issue.History.Add(new DocumentHistory
        {
            ActorId = actorId, ActorName = actorName, CreatedAtUtc = now, Action = "OrderIssue",
            Details = JsonSerializer.Serialize(new { issue.OrderN, issue.StoreN, order.Status })
        });
        db.Documents.Add(issue);
        db.Set<OrderEvent>().Add(new OrderEvent
        {
            OrderN = order.N, ActorId = actorId, OccurredAtUtc = now, Status = order.Status, Action = "OrderIssue",
            Details = JsonSerializer.Serialize(new { issue.StoreN, Quantity = goods.Sum(i => (long)i.Quantity) })
        });
    }
}
