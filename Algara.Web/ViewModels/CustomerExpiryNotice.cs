using Algara.Data.Data;
using Algara.Data.Models;
using Algara.Web.Services.Checkout;
using Microsoft.EntityFrameworkCore;

namespace Algara.Web.ViewModels;

// For private order details only. Do not infer a deadline from the age of a
// legacy order or treat an absent payment plan as evidence that nothing was paid.
public sealed record CustomerExpiryNotice(DateTime DeadlineUtc, decimal Paid, decimal? UpfrontDue)
{
    public bool Elapsed(DateTime now) => Paid <= 0m && DeadlineUtc <= now;

    public string MessageKey(DateTime now) => Paid > 0m
        ? UpfrontDue > 0m ? "ExpiryPartial" : "ExpiryPaid"
        : Elapsed(now) ? "ExpiryElapsed"
        : UpfrontDue == 0m ? "ExpiryNoAdvance"
        : UpfrontDue > 0m ? "ExpiryAdvance" : "ExpiryUnknown";

    public static async Task<CustomerExpiryNotice?> LoadAsync(ShopDbContext db, Order order,
        CustomerPaymentSummary? payment, CancellationToken ct)
    {
        if (order.Status != OrderStatus.Pending || order.ExpiresAtUtc is not DateTime deadline) return null;
        if (payment?.Plan is { } plan) return new(deadline, plan.Paid, plan.UpfrontDue);

        var paid = await db.OrderPayments.Where(p => p.OrderN == order.N).SumAsync(p => (decimal?)p.Amount, ct) ?? 0m;
        var terms = await OrderAutomation.AssessAsync(db, order, paid, ct);
        return new(deadline, paid, terms.KnownTerms ? terms.Shortfall : null);
    }
}
