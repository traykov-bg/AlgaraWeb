using System.Security.Claims;
using Algara.Data.Models;
using Algara.Identity.Authorization;
using Algara.Web.ViewModels.Admin;
using Microsoft.EntityFrameworkCore;

namespace Algara.Web.Services.Warehouse;

public sealed partial class WarehousePostingService
{
    public Task<(int InvoiceN, string? Error)> IssueCreditNoteAsync(CreditNoteRequest request,
        ClaimsPrincipal actor, CancellationToken ct) =>
        WriteCoreAsync<Invoice>(request.CompanyN, actor, ct, async p =>
        {
            if (request.SubmissionId == Guid.Empty || request.DocumentN.HasValue == request.RefundN.HasValue)
                throw new Rejected(Stale);
            var prior = await db.Invoices.AsNoTracking().Include(i => i.Details)
                .SingleOrDefaultAsync(i => i.SubmissionId == request.SubmissionId, ct);
            if (prior != null)
            {
                if (prior.ActorId != p.ActorId || prior.CompanyN != p.Company.N ||
                    prior.Direction != DocumentDirection.Outgoing || prior.InvoiceTypeN != InvoiceType.Credit || prior.Details == null ||
                    prior.Details.DocumentN != request.DocumentN || prior.Details.PaymentN != request.RefundN)
                    throw new Rejected(Reused);
                return prior;
            }
            var (note, error) = await new SalesQueries(db, clock).CreditNoteAsync(request.DocumentN, request.RefundN, ct);
            if (note == null) throw new Rejected(error ?? Stale);
            if (CreditNoteRules.Fingerprint(note) != request.Fingerprint) throw new Rejected(Stale);
            return await AddCreditNoteAsync(note, request.SubmissionId, p, ct);
        }, i => i.N, orders: true, payment: false, salePermission: PermissionCatalog.Payments.Correct, requireChangeStatus: true);

    // In a paired issue EF resolves the new receipt key in the same SaveChanges.
    private async Task<Invoice> AddCreditNoteAsync(CreditNotePreview note, Guid submissionId,
        Posting p, CancellationToken ct, Document? paired = null)
    {
        if (note.CompanyN != p.Company.N || note.InvoiceDate != p.Today) throw new Rejected(Stale);
        string number;
        try { number = await numbers.AllocateInvoiceAsync(p.Company.N, InvoiceType.Credit, DocumentDirection.Outgoing, ct: ct); }
        catch (InvalidOperationException) { throw new Rejected("Проверете фирмената номерация на фактурите."); }
        var invoice = CreditNoteRules.Create(note, submissionId, number, p.ActorId, p.ActorName, p.Now, paired);
        db.Invoices.Add(invoice);
        return invoice;
    }
}
