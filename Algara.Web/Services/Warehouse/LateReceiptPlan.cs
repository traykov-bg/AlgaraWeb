using Algara.Data.Data;
using Algara.Data.Models;
using Microsoft.EntityFrameworkCore;

namespace Algara.Web.Services.Warehouse;

internal enum LateIssue { Catalogue, Warehouse, Reserved, Services }

// A delivered status alone does not establish how the goods left stock. Reconstruct the
// evidence both for preview and under the posting lock before accepting the signed preview.
internal sealed record LateReceiptPlan(LateIssue Kind, DateOnly HandoverOn, int? StoreN,
    DateTime? OriginalTime = null, Guid? OriginalSubmission = null, Dictionary<int, int>? OriginalLines = null,
    DateOnly? OriginalPostedOn = null)
{
    // Even reopening the same order invalidates a preview from before that decision.
    public int? ReviewN { get; init; }

    internal string Description => Kind switch
    {
        LateIssue.Catalogue => "Стоката е приспадната преди включването на склада. Няма ново изписване или нов оборот.",
        LateIssue.Warehouse => "Стоката е изписана по поръчката. Разписката използва същото движение и себестойност.",
        LateIssue.Reserved => "Има пълен резерв без изписване. При издаването резервът ще се освободи и стоката ще се изпише веднъж.",
        _ => "Поръчката съдържа само услуги. Наличностите няма да се променят."
    };

    internal const string Unclear = "Не може да се докаже еднократното изписване. Сверете датата на предаване, складовите движения и резервираните бройки.";

    internal static async Task<(LateReceiptPlan? Plan, string? Error)> ReadAsync(ShopDbContext db, Order order,
        int companyN, DateOnly today, CancellationToken ct)
    {
        if (order.Status is not (OrderStatus.Delivered or OrderStatus.Shipped) ||
            order.Status == OrderStatus.Delivered && (order.DeliveredOn == null || order.DeliveredOn > today))
            return (null, Unclear);
        var active = await db.WarehouseActivations.Where(a => a.CompanyN == companyN)
            .Select(a => (DateTime?)a.ActivatedAtUtc).SingleOrDefaultAsync(ct);
        if (!active.HasValue) return (null, Unclear);
        if (order.CreditedAmount != 0 || order.DebitedAmount != 0 ||
            await db.ActiveInvoiceReceipts.AnyAsync(r => r.OrderN == order.N, ct) ||
            await db.SalesReportSources.AnyAsync(s => s.OrderN == order.N && s.Kind == "Sale", ct) ||
            await OrderIssueService.Sales(db.ActiveDocuments).AnyAsync(d => d.OrderN == order.N, ct))
            return (null, "Поръчката вече има документ или отчетена продажба. Проверете свързаните документи.");

        var issue = await db.ActiveDocuments.AsNoTracking().Include(d => d.Items).Include(d => d.Store).ThenInclude(s => s.Partner)
            .SingleOrDefaultAsync(d => d.OrderN == order.N && d.DocumentTypeN == DocumentType.OrderIssue, ct);
        if (issue != null && (issue.Store.Partner.CompanyPartnerN != companyN || !issue.Store.Partner.IsActive))
            return (null, "Проверете фирмата и склада на първоначалното изписване.");
        var goods = order.OrderItems.Where(i => !i.IsService).ToArray();
        var ids = goods.Select(i => i.N).ToArray();
        if (await db.DocumentItems.AnyAsync(i => i.OrderItemN.HasValue && ids.Contains(i.OrderItemN.Value) &&
                i.StockValue != null && i.Quantity < 0 && i.Document.DocumentTypeN != DocumentType.OrderIssue &&
                i.Document.DocumentTypeN != DocumentType.Transfer, ct))
            return (null, Unclear);
        var holds = await db.StoreReservations.AsNoTracking().Include(r => r.StoreStock)
            .Where(r => r.OrderItem.OrderN == order.N).ToListAsync(ct);
        DateOnly? day = issue?.DocumentDate ?? order.DeliveredOn;
        if (issue == null)
        {
            var shipped = await db.Set<OrderEvent>().Where(e => e.OrderN == order.N &&
                    e.Action == "StatusChanged" && e.Status == OrderStatus.Shipped)
                .OrderByDescending(e => e.N).Select(e => (DateTime?)e.OccurredAtUtc).FirstOrDefaultAsync(ct);
            if (shipped.HasValue)
            {
                day = OrderTime.Day(shipped.Value);
                if (order.DeliveredOn < day) return (null, Unclear);
            }
        }
        if (!day.HasValue || day > today) return (null, Unclear);
        var plan = Decide(goods, holds, issue, day.Value, OrderTime.Day(active.Value));
        if (plan == null) return (null, Unclear);
        var decision = await HandoverReviewQueue.Decisions(db, companyN, order.N)
            .Select(r => new { r.N, r.Action }).FirstOrDefaultAsync(ct);
        if (decision?.Action == "Leave") return (null, HandoverReviewQueue.Left);
        return (plan with { ReviewN = decision?.N }, null);
    }

    internal static LateReceiptPlan? Decide(OrderItem[] goods, IReadOnlyList<StoreReservation> holds, Document? issue,
        DateOnly day, DateOnly activated)
    {
        if (goods.Any(i => i.Quantity <= 0)) return null;
        if (goods.Length == 0)
            return holds.Count == 0 && issue == null ? new(LateIssue.Services, day, null) : null;
        if (issue != null)
        {
            if (holds.Count != 0 || issue.Items.Count != goods.Length || issue.PostedOn < activated ||
                goods.Any(i => i.DeductedQuantity != 0 || i.ReservedQuantity != 0)) return null;
            var links = new Dictionary<int, int>();
            foreach (var item in goods.OrderBy(i => i.N))
            {
                var line = issue.Items.FirstOrDefault(l => l.OrderItemN == item.N);
                if (line == null || line.ProductN != item.ProductN || line.VariantN != item.VariantN ||
                    line.Quantity != -item.Quantity || line.StockValue is null or > 0 || line.CostPrice is null or < 0 ||
                    line.IsService || line.ValueOnly) return null;
                links.Add(item.N, line.N);
            }
            return new(LateIssue.Warehouse, day, issue.StoreN, issue.CreatedAtUtc, issue.SubmissionId, links, issue.PostedOn);
        }
        if (day < activated && holds.Count == 0 && goods.All(i => i.DeductedQuantity == i.Quantity))
            return new(LateIssue.Catalogue, day, null);
        if (day < activated || holds.Count != goods.Length || holds.Select(r => r.StoreStock.StoreN).Distinct().Count() != 1)
            return null;
        foreach (var item in goods)
        {
            var hold = holds.FirstOrDefault(r => r.OrderItemN == item.N);
            if (item.DeductedQuantity != 0 || hold == null || hold.Quantity != item.Quantity ||
                !item.IndividualManufacture && item.ReservedQuantity != item.Quantity ||
                hold.StoreStock.ProductN != item.ProductN || hold.StoreStock.VariantN != item.VariantN ||
                hold.StoreStock.ReservedQuantity < hold.Quantity || hold.StoreStock.Quantity < hold.StoreStock.ReservedQuantity)
                return null;
        }
        return new(LateIssue.Reserved, day, holds[0].StoreStock.StoreN);
    }

    internal void Apply(Document doc)
    {
        doc.HandoverOn = HandoverOn;
        doc.OriginalCreatedAtUtc = OriginalTime;
        doc.OriginalSubmissionId = OriginalSubmission;
        if (OriginalPostedOn.HasValue) doc.PostedOn = OriginalPostedOn.Value;
        foreach (var line in doc.Items.Where(i => !i.IsService))
        {
            line.IsCatalogueIssue = Kind == LateIssue.Catalogue;
            line.OriginalItemN = OriginalLines?[line.OrderItemN!.Value];
        }
    }
}
