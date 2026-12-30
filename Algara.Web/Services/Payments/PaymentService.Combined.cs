using System.Security.Claims;
using System.Text.Json;
using Algara.Data.Models;
using Algara.Identity.Authorization;
using Algara.Web.Services.Warehouse;
using Microsoft.EntityFrameworkCore;

namespace Algara.Web.Services.Payments;

public sealed partial class PaymentService
{
    public async Task<CombinedPayments?> CombinedAsync(int invoiceN, CancellationToken ct, bool history = true)
    {
        if (await new SalesQueries(db, clock).CompanyAsync(ct) is not { } company) return null;
        var invoice = await db.Invoices.AsNoTracking().Where(i => i.N == invoiceN && i.CompanyN == company.N &&
                i.Direction == DocumentDirection.Outgoing && i.InvoiceTypeN == InvoiceType.Sale && i.Status == "Issued")
            .Select(i => new { i.Number, i.InvoiceDate, i.PayType, Count = i.Receipts.Count }).SingleOrDefaultAsync(ct);
        if (invoice == null || invoice.Count < 2) return null;

        // Membership comes exclusively from the issued invoice. Delivery sites and buyers may differ.
        var orders = await (from r in db.ActiveInvoiceReceipts.AsNoTracking()
            join o in db.Orders on r.OrderN equals o.N
            where r.InvoiceN == invoiceN && r.Document.OrderN == o.N && r.Document.Direction == DocumentDirection.Outgoing &&
                r.Document.DocumentTypeN == DocumentType.Receipt &&
                r.Document.Store.Partner.CompanyPartnerN == company.N &&
                (o.Status == OrderStatus.Delivered || o.Status == OrderStatus.Shipped)
            orderby o.CreatedAt, o.N
            select new CombinedBalance(o.N, o.CreatedAt, r.DocumentN, r.Number, o.TotalAmount + o.DebitedAmount - o.CreditedAmount,
                o.Payments.Sum(p => (decimal?)p.Amount) ?? 0m, o.RowVersion) { DebitedAmount = o.DebitedAmount }).ToListAsync(ct);
        if (orders.Count != invoice.Count || orders.Select(o => o.OrderN).Distinct().Count() != orders.Count) return null;

        var methods = await db.PaymentMethods.AsNoTracking().Where(m => m.IsActive).OrderBy(m => m.N).ToListAsync(ct);
        var page = new CombinedPayments(invoiceN, company.N, invoice.Number, invoice.InvoiceDate, PaymentRules.Today(clock),
            invoice.PayType, orders, methods);
        if (history)
        {
            // A replacement keeps all orders. After cancellation without replacement, a new
            // combined invoice may reuse only some of them. Only follow explicit replacements.
            var anchor = orders[0].OrderN;
            var predecessors = await db.InvoiceCancellations.AsNoTracking()
                .Where(c => c.ReplacementN.HasValue && c.Invoice.CompanyN == company.N &&
                    c.Invoice.Receipts.Any(r => r.OrderN == anchor))
                .Select(c => new { Previous = c.InvoiceN, Next = c.ReplacementN!.Value })
                .ToDictionaryAsync(c => c.Next, c => c.Previous, ct);
            var invoiceNs = CombinedPaymentRules.InvoiceChain(invoiceN, predecessors);
            var entries = await db.OrderPayments.AsNoTracking()
                .Where(p => p.CombinedInvoiceN.HasValue && invoiceNs.Contains(p.CombinedInvoiceN.Value))
                .OrderBy(p => p.N).ToListAsync(ct);
            page.History = CombinedPaymentRules.History(entries);
        }
        return page;
    }

    public Task<string?> RecordCombinedAsync(CombinedPaymentTicket ticket, CombinedPaymentInput input,
        ClaimsPrincipal actor, CancellationToken ct) =>
        WriteAsync(actor, PermissionCatalog.Payments.Record, async () =>
        {
            const string stale = "Поръчките или плащанията са променени. Проверете разпределението отново.";
            if (ticket.SubmissionId == Guid.Empty || actor.FindFirstValue(ClaimTypes.NameIdentifier) != ticket.Actor ||
                !await CanViewPaymentsAsync(actor, ct, invoice: true))
                return "Нямате право за запис на това плащане.";
            var page = await CombinedAsync(ticket.InvoiceN, ct, history: false);
            if (page == null) return stale;

            var previous = await db.OrderPayments.AsNoTracking().SingleOrDefaultAsync(p => p.SubmissionId == ticket.SubmissionId, ct);
            if (previous != null)
                return previous.ActorId == ticket.Actor && previous.CombinedInvoiceN == page.InvoiceN &&
                    previous.Kind == PaymentEntryKind.Receipt && previous.Amount == input.Amount &&
                    previous.MethodN == input.MethodN && previous.Location == input.Location &&
                    previous.PaidOn == input.PaidOn && previous.Note == input.Note
                    ? null : "Този формуляр вече е използван за друго плащане.";

            if (ticket.Fingerprint != page.Fingerprint()) return stale;
            var parts = CombinedPaymentRules.Allocate(page.Orders, input.Amount);
            if (parts.Length == 0) return "Въведете положителна сума до общия остатък по поръчките.";
            var method = page.Methods.SingleOrDefault(m => m.N == input.MethodN);
            if (method == null) return "Изберете активен начин на плащане.";
            if (input.PaidOn < page.InvoiceDate || input.PaidOn > page.Today ||
                string.IsNullOrWhiteSpace(input.Location) || input.Location.Length > 200 || input.Note?.Length > 1000)
                return "Проверете датата, мястото и бележката към плащането.";
            if (await CashReceiptRules.OrderErrorAsync(db, method.N, input.Amount,
                    page.Orders.Select(o => o.OrderN).ToArray(), ct) is { } limit)
                return limit;

            var now = clock.GetUtcNow().UtcDateTime;
            var receipt = new OrderPayment
            {
                SubmissionId = ticket.SubmissionId, CombinedInvoiceN = page.InvoiceN, OrderN = parts[0].OrderN,
                Kind = PaymentEntryKind.Receipt, Amount = input.Amount, MethodN = method.N, MethodName = method.Name,
                Location = input.Location, PaidOn = input.PaidOn, Note = input.Note, RecordedAtUtc = now,
                ActorId = ticket.Actor, ActorName = actor.Identity?.Name ?? ticket.Actor
            };
            var ids = parts.Select(p => p.OrderN).ToArray();
            var orders = await db.Orders.Where(o => ids.Contains(o.N)).ToDictionaryAsync(o => o.N, ct);
            var documents = page.Orders.ToDictionary(o => o.OrderN, o => o.DocumentN);
            foreach (var entry in CombinedPaymentRules.Entries(receipt, parts))
            {
                entry.SettlementDocumentN = documents[entry.OrderN];
                db.OrderPayments.Add(entry);
            }
            foreach (var part in parts)
            {
                var order = orders[part.OrderN];
                AdvanceOrderVersion(db.Entry(order));
                db.Set<OrderEvent>().Add(new OrderEvent
                {
                    OrderN = order.N, Action = "PaymentRecorded", ActorId = ticket.Actor, OccurredAtUtc = now,
                    Status = order.Status, Details = JsonSerializer.Serialize(new
                    {
                        Kind = order.N == receipt.OrderN ? PaymentEntryKind.Receipt : PaymentEntryKind.Allocation,
                        ticket.SubmissionId, page.InvoiceN, part.Amount
                    })
                });
            }
            db.Set<InvoiceHistory>().Add(new InvoiceHistory
            {
                InvoiceN = page.InvoiceN, CreatedAtUtc = now, ActorId = ticket.Actor, ActorName = receipt.ActorName,
                Action = "PaymentRecorded", Details = JsonSerializer.Serialize(new
                {
                    ticket.SubmissionId, input.Amount, input.PaidOn, method.Name, Parts = parts
                })
            });
            return null;
        }, ct);
}
