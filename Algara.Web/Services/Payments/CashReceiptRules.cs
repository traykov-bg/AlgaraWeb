using Algara.Data.Data;
using Algara.Data.Models;
using Microsoft.EntityFrameworkCore;

namespace Algara.Web.Services.Payments;

internal static class CashReceiptRules
{
    internal static string? Error(int methodN, decimal amount, decimal sale) =>
        CashPaymentLimit.Applies(methodN, Math.Max(amount, sale)) ? CashPaymentLimit.Message : null;

    // Inside the payment transaction, orderNs identifies one order or the orders on one invoice.
    internal static async Task<string?> OrderErrorAsync(ShopDbContext db, int methodN, decimal amount,
        int[] orderNs, CancellationToken ct)
    {
        if (methodN is not (1 or 4)) return null;

        // A combined invoice may also be paid from an individual order's ledger.
        // SplitFromN records fulfilment history and does not identify a common invoice.
        var invoices = db.ActiveInvoiceReceipts.Where(r => orderNs.Contains(r.OrderN)).Select(r => r.InvoiceN);
        var members = await db.ActiveInvoiceReceipts.Where(r => invoices.Contains(r.InvoiceN))
            .Select(r => new { r.OrderN, r.Invoice.TotalAmount }).ToListAsync(ct);
        if (members.Any(r => CashPaymentLimit.Reached(r.TotalAmount))) return CashPaymentLimit.Message;

        var billed = orderNs.Concat(members.Select(r => r.OrderN)).Distinct().ToArray();
        var sales = await db.Orders.Where(o => billed.Contains(o.N))
            .Select(o => o.Status == OrderStatus.Cancelled ? 0m : o.TotalAmount + o.DebitedAmount)
            .ToListAsync(ct);
        if (billed.Length == 0 || sales.Count != billed.Length) return "Не са намерени всички поръчки за плащането.";
        return Error(methodN, amount, sales.Sum());
    }
}
