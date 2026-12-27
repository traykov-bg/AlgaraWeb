using System.Security.Claims;
using Algara.Data.Models;
using Algara.Identity.Authorization;
using Algara.Web.ViewModels.Admin;
using Microsoft.EntityFrameworkCore;

namespace Algara.Web.Services.Warehouse;

public sealed partial class WarehousePostingService
{
    public Task<(int InvoiceN, string? Error)> IssueInvoiceAsync(InvoiceRequest request, ClaimsPrincipal actor,
        CancellationToken ct) =>
        WriteCoreAsync<Invoice>(request.CompanyN, actor, ct, async p =>
        {
            if (request.SubmissionId == Guid.Empty ||
                (request.Combined == null ? request.PaymentN.HasValue == request.ReceiptN.HasValue :
                    request.PaymentN.HasValue || request.ReceiptN.HasValue || !request.Combined.IsValid))
                throw new Rejected(Stale);
            var prior = await db.Invoices.AsNoTracking().Where(i => i.SubmissionId == request.SubmissionId)
                .Include(i => i.Receipts).Include(i => i.Details).SingleOrDefaultAsync(ct);
            if (prior != null)
            {
                if (prior.ActorId != p.ActorId || prior.CompanyN != p.Company.N ||
                    (request.Combined != null ? prior.PartnerN != request.RecipientN ||
                        !request.Combined.ReceiptNs.ToHashSet().SetEquals(prior.Receipts.Select(r => r.DocumentN)) :
                     request.PaymentN.HasValue ? prior.InvoiceTypeN != InvoiceType.Advance || prior.Details?.PaymentN != request.PaymentN :
                        prior.Receipts.Count != 1 || prior.Receipts[0].DocumentN != request.ReceiptN))
                    throw new Rejected(Reused);
                return prior;
            }

            // A second tab has another submission id. Only the original request may replay.
            var queries = new SalesQueries(db, clock);
            InvoicePage draft;
            if (request.Combined is { } selection)
            {
                var (combined, error) = await queries.CombinedDraftAsync(request.RecipientN, selection,
                    request.MethodN, ct);
                draft = combined ?? throw new Rejected(error ?? Stale);
            }
            else if (request.PaymentN is long paymentN)
            {
                if (await db.InvoiceAdvances.AnyAsync(a => a.PaymentN == paymentN, ct))
                    throw new Rejected("По това плащане вече е издадена авансова фактура.");
                draft = await queries.AdvanceAsync(paymentN, request.RecipientN, null, ct) ?? throw new Rejected(Stale);
            }
            else
            {
                if (await db.ActiveInvoiceReceipts.AnyAsync(r => r.DocumentN == request.ReceiptN, ct))
                    throw new Rejected("По тази разписка вече е издадена фактура. Отворете я от регистъра.");
                draft = await queries.InvoiceAsync(request.ReceiptN!.Value, request.RecipientN, null,
                    request.MethodN ?? 0, ct, request.NoExternalAdvance) ?? throw new Rejected(Stale);
            }
            if (InvoiceIssuance.BlockReason(draft) is { } reason) throw new Rejected(reason);
            if (draft.InvoiceDate != p.Today || InvoiceIssuance.Fingerprint(draft) != request.Fingerprint)
                throw new Rejected(Stale);

            return await AddInvoiceAsync(draft, request.SubmissionId, p, ct);
        }, invoice => invoice.N, orders: true, payment: false, salePermission: PermissionCatalog.Orders.ChangeStatus);

    private async Task<Invoice> AddInvoiceAsync(InvoicePage draft, Guid submissionId, Posting p, CancellationToken ct)
    {
        var type = draft is ProformaPreview ? InvoiceType.Proforma :
            draft is AdvancePreview ? InvoiceType.Advance : InvoiceType.Sale;
        var series = draft is ProformaPreview ? InvoiceNumber.Proforma : InvoiceNumber.Issued;
        if (!await db.InvoiceTypes.AnyAsync(t => t.N == type && t.Direction == DocumentDirection.Outgoing &&
                t.InvoiceNumberN == series, ct))
            throw new Rejected(draft is ProformaPreview
                ? "Проверете поредицата за проформи." : "Проверете поредицата за издадените фактури.");
        string number;
        try { number = await numbers.AllocateInvoiceAsync(p.Company.N, type, ct: ct); }
        catch (InvalidOperationException)
        {
            throw new Rejected(draft is ProformaPreview
                ? "Проверете фирмената номерация на проформите." : "Проверете фирмената номерация на фактурите.");
        }
        if (draft is ProformaPreview) number = number.PadLeft(10, '0');
        var invoice = InvoiceIssuance.Create(draft, submissionId, number, p.ActorId, p.ActorName, p.Now);
        db.Invoices.Add(invoice);
        return invoice;
    }
}
