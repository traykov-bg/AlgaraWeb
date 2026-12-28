using Algara.Data.Data;
using Algara.Data.Models;
using Algara.Web.ViewModels.Admin;
using Microsoft.EntityFrameworkCore;

namespace Algara.Web.Services.Warehouse;

// The store activation owns the order book. Order.PartnerN identifies the buyer, not the issuer.
// A handover can predate both the first stock movement and any payments in the current month.
internal static class HandoverReviewQueue
{
    internal const int PageSize = 12;
    internal const string Left = "Поръчката е оставена без разписка. Отворете нов преглед преди издаване.";

    internal static IQueryable<HandoverReview> Decisions(ShopDbContext db, int company, int order) =>
        db.HandoverReviews.AsNoTracking().Where(r => r.CompanyN == company && r.OrderN == order)
            .OrderByDescending(r => r.N);

    internal sealed class Entry
    {
        public int OrderN { get; init; }
        public OrderStatus Status { get; init; }
        public DateOnly? Delivered { get; init; }
        public DateOnly? Handover { get; init; }
        public DateTime? Shipped { get; init; }
        public decimal Total { get; init; }
        public bool HasIssue { get; init; }
        public int? ReceiptN { get; init; }
        public string? Number { get; init; }
        public DateOnly? IssuedOn { get; init; }
        public string? Decision { get; init; }
        public int? Revision { get; init; }
        public bool Done => ReceiptN.HasValue || Decision == "Leave";

        public HandoverReviewRow Row() => new(OrderN, Status,
            Handover ?? (Shipped.HasValue ? OrderTime.Day(Shipped.Value) : Delivered), Total,
            ReceiptN.HasValue ? "Receipt" : Decision is "Leave" or "Defer" ? Decision : "Open", ReceiptN, Number) { DeliveredOn = Delivered };
    }

    internal static IQueryable<Entry> Entries(ShopDbContext db, int company)
    {
        var sales = OrderIssueService.Sales(db.ActiveDocuments).Where(d => d.DocumentTypeN == DocumentType.Receipt);
        var issues = db.ActiveDocuments.Where(d => d.DocumentTypeN == DocumentType.OrderIssue);
        var reviews = db.HandoverReviews.Where(r => r.CompanyN == company);
        return from o in db.Orders.AsNoTracking()
               where o.Status == OrderStatus.Delivered || o.Status == OrderStatus.Shipped
               from sale in sales.Where(d => d.OrderN == o.N).DefaultIfEmpty()
               where sale == null || sale.HandoverOn.HasValue && sale.Store.Partner.CompanyPartnerN == company
               from issue in issues.Where(d => d.OrderN == o.N).DefaultIfEmpty()
               where issue == null || issue.Store.Partner.CompanyPartnerN == company
               where !db.StoreReservations.Any(r => r.OrderItem.OrderN == o.N &&
                   r.StoreStock.Store.Partner.CompanyPartnerN != company)
               where !db.InvoiceAdvances.Any(a => a.OrderN == o.N && a.Invoice.CompanyN != company)
               from review in reviews.Where(r => r.OrderN == o.N).OrderByDescending(r => r.N).Take(1).DefaultIfEmpty()
               select new Entry
               {
                   OrderN = o.N, Status = o.Status, Delivered = o.DeliveredOn, HasIssue = issue != null,
                   Total = o.TotalAmount + o.DebitedAmount - o.CreditedAmount,
                   Handover = sale != null ? sale.HandoverOn : issue != null ? issue.DocumentDate : null,
                   Shipped = db.Set<OrderEvent>().Where(e => e.OrderN == o.N && e.Action == "StatusChanged" &&
                       e.Status == OrderStatus.Shipped).OrderByDescending(e => e.N)
                       .Select(e => (DateTime?)e.OccurredAtUtc).FirstOrDefault(),
                   ReceiptN = sale == null ? null : sale.N, Number = sale == null ? null : sale.Number,
                   IssuedOn = sale == null ? null : sale.DocumentDate,
                   Decision = review == null ? null : review.Action, Revision = review == null ? null : review.N
               };
    }

    internal static IQueryable<Entry> Group(IQueryable<Entry> rows, bool done) => done
        ? rows.Where(r => r.ReceiptN.HasValue || r.Decision == "Leave")
        : rows.Where(r => !r.ReceiptN.HasValue && (r.Decision == null || r.Decision != "Leave"));

    internal static Task<int> PendingCountAsync(ShopDbContext db, int companyN, CancellationToken ct) =>
        Group(Entries(db, companyN), false).CountAsync(ct);

    internal static bool MayLeave(LateIssue? kind) =>
        kind is LateIssue.Catalogue or LateIssue.Warehouse or LateIssue.Services;

    internal static bool Accepts(string? lastAction, LateIssue? kind, string action) =>
        lastAction == "Leave" ? action == "Reopen" : action == "Defer" || action == "Leave" && MayLeave(kind);
}
