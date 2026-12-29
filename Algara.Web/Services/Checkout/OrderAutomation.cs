using System.Text.Json;
using Algara.Data.Data;
using Algara.Data.Models;
using Algara.Web.Services.Payments;
using Microsoft.EntityFrameworkCore;

namespace Algara.Web.Services.Checkout;

public sealed record OrderPaymentAssessment(bool KnownTerms, decimal Required, decimal Shortfall,
    bool FullTransfer, bool Sufficient);

public static class OrderAutomation
{
    public static async Task<OrderAutomationSettings> SettingsAsync(ShopDbContext db, CancellationToken ct) =>
        await db.Set<OrderAutomationSettings>().AsNoTracking().SingleOrDefaultAsync(s => s.N == 1, ct) ?? new();

    internal static OrderPaymentAssessment Assess(Order order, decimal paid, bool exempt)
    {
        var choice = CheckoutPayment.Choice(order);
        var snapshot = OrderSnapshotJson.Read(order.DeliverySnapshot);
        // Staff orders (including proforma conversions) record OnReceipt without a
        // storefront checkout version. Don't infer payment terms for historic orders.
        var staff = order.CreatedByStaffId != null && snapshot.Method() != null &&
            snapshot.Text("Payment") == CheckoutPayment.Receipt && snapshot.Text("PaymentPlan") == null;
        var known = (choice != null || staff) && order.DepositPercent is >= 0m and <= 100m &&
            snapshot.Field("IsTest").ValueKind != JsonValueKind.True;
        var fullTransfer = choice == CheckoutPayment.Transfer;
        var required = known ? fullTransfer ? order.AmountDue : PaymentRules.Deposit(order, exempt) : 0m;
        var shortfall = Math.Max(0m, required - paid);
        return new(known, required, shortfall, fullTransfer, known && paid > 0m && shortfall == 0m);
    }

    public static async Task<OrderPaymentAssessment> AssessAsync(ShopDbContext db, Order order, decimal paid,
        CancellationToken ct)
    {
        var frozen = order.Status == OrderStatus.Pending ? null : order.DepositExempt;
        var exempt = frozen ?? (await PaymentRules.PartnerAsync(db, order, ct))?.DepositExempt == true;
        return Assess(order, paid, exempt);
    }

    public static async Task<IReadOnlyDictionary<int, OrderPaymentAssessment>> AssessManyAsync(
        ShopDbContext db, IReadOnlyCollection<Order> orders, IReadOnlyDictionary<int, decimal> paid,
        CancellationToken ct)
    {
        // Match PartnerAsync when the customer has a single active site, without
        // one lookup per row. Confirmed orders retain their own agreed exemption.
        var users = orders.Where(o => !o.PartnerN.HasValue && o.UserN.HasValue).Select(o => o.UserN!.Value).Distinct().ToArray();
        Dictionary<int, int> links = users.Length == 0 ? [] : await db.ActivePartnerLinks()
            .Where(l => users.Contains(l.UserN)).GroupBy(l => l.UserN).Where(g => g.Count() == 1)
            .Select(g => new { UserN = g.Key, PartnerN = g.Max(l => l.PartnerN) }).ToDictionaryAsync(l => l.UserN, l => l.PartnerN, ct);
        int Site(Order order) => order.PartnerN ?? links.GetValueOrDefault(order.UserN ?? 0);
        var sites = orders.Select(Site).Where(n => n > 0).Distinct().ToArray();
        HashSet<int> exempt = sites.Length == 0 ? [] : await db.CustomerPartners()
            .Where(p => sites.Contains(p.N) && p.IsActive && p.DepositExempt).Select(p => p.N).ToHashSetAsync(ct);
        return orders.ToDictionary(o => o.N, o => Assess(o, paid.GetValueOrDefault(o.N),
            (o.Status == OrderStatus.Pending ? null : o.DepositExempt) ?? exempt.Contains(Site(o))));
    }

    public static async Task<int[]> OverdueIdsAsync(ShopDbContext db, IQueryable<Order> query,
        DateTime now, CancellationToken ct)
    {
        // Payment choices are held in a versioned JSON snapshot. Only consider
        // expired pending orders with money on account, before paging the queue.
        var candidates = await query.AsNoTracking().Where(o => o.Status == OrderStatus.Pending && o.ExpiresAtUtc <= now)
            .Select(o => new { Order = o, Paid = o.Payments.Sum(p => (decimal?)p.Amount) ?? 0m })
            .Where(x => x.Paid > 0m).ToListAsync(ct);
        if (candidates.Count == 0) return [];
        var states = await AssessManyAsync(db, candidates.Select(x => x.Order).ToArray(),
            candidates.ToDictionary(x => x.Order.N, x => x.Paid), ct);
        return states.Where(x => x.Value.KnownTerms && x.Value.Shortfall > 0m).Select(x => x.Key).ToArray();
    }
}
