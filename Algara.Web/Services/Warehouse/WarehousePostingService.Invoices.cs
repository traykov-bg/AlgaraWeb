using System.Security.Claims;
using Algara.Data.Models;
using Algara.Identity.Authorization;
using Microsoft.EntityFrameworkCore;

namespace Algara.Web.Services.Warehouse;

public sealed partial class WarehousePostingService
{
    public Task<(int InvoiceN, string? Error)> IssueInvoiceAsync(InvoiceRequest request, ClaimsPrincipal actor,
        CancellationToken ct) =>
        WriteCoreAsync<Invoice>(request.CompanyN, actor, ct, async p =>
        {
            if (request.SubmissionId == Guid.Empty) throw new Rejected(Stale);
            var prior = await db.Invoices.AsNoTracking().Where(i => i.SubmissionId == request.SubmissionId)
                .Include(i => i.Receipts).SingleOrDefaultAsync(ct);
            if (prior != null)
            {
                if (prior.ActorId != p.ActorId || prior.CompanyN != p.Company.N ||
                    !prior.Receipts.Any(r => r.DocumentN == request.ReceiptN))
                    throw new Rejected(Reused);
                return prior;
            }

            // A second tab has another submission id. Only the original request may replay.
            if (await db.InvoiceReceipts.AnyAsync(r => r.DocumentN == request.ReceiptN, ct))
                throw new Rejected("По тази разписка вече е издадена фактура. Отворете я от регистъра.");
            var draft = await new SalesQueries(db, clock).InvoiceAsync(request.ReceiptN, request.RecipientN, null,
                request.MethodN ?? 0, ct) ?? throw new Rejected(Stale);
            if (InvoiceIssuance.BlockReason(draft) is { } reason) throw new Rejected(reason);
            if (draft.InvoiceDate != p.Today || InvoiceIssuance.Fingerprint(draft) != request.Fingerprint)
                throw new Rejected(Stale);

            string number;
            try { number = await numbers.AllocateInvoiceAsync(p.Company.N, InvoiceType.Sale, ct: ct); }
            catch (InvalidOperationException) { throw new Rejected("Проверете фирмената номерация на фактурите."); }
            var invoice = InvoiceIssuance.Create(draft, request.SubmissionId, number, p.ActorId, p.ActorName, p.Now);
            db.Invoices.Add(invoice);
            return invoice;
        }, invoice => invoice.N, orders: true, payment: false, salePermission: PermissionCatalog.Orders.ChangeStatus);
}
