using System.Security.Claims;
using Algara.Data.Models;
using Algara.Identity.Authorization;
using Microsoft.EntityFrameworkCore;

namespace Algara.Web.Services.Warehouse;

public sealed partial class WarehousePostingService
{
    public async Task<(int InvoiceN, string? Error, bool InvalidInput)> RegisterExternalCreditNoteAsync(
        CreditNoteRequest request, ExternalCreditNoteInput input, PreparedPrivateDocument original,
        ClaimsPrincipal actor, CancellationToken ct)
    {
        var invalid = false;
        var result = await WriteCoreAsync<Invoice>(request.CompanyN, actor, ct, async p =>
        {
            if (request.SubmissionId == Guid.Empty || request.DocumentN.HasValue == request.RefundN.HasValue ||
                original.Contents.Length is <= 0 or > PrivateDocumentUploads.MaxBytes ||
                PrivateDocumentUploads.ContentType(original.Extension) == null)
                throw new Rejected(Stale);

            var previous = await db.Invoices.AsNoTracking().Include(i => i.Details).ThenInclude(c => c!.CreditFile)
                .SingleOrDefaultAsync(i => i.SubmissionId == request.SubmissionId, ct);
            if (previous != null)
            {
                if (previous.Direction != DocumentDirection.Outgoing || previous.InvoiceTypeN != InvoiceType.Credit ||
                    !ExternalCreditNoteRules.Matches(previous, request, input, original, p.ActorId))
                    throw new Rejected(Reused);
                return previous;
            }

            var queries = new SalesQueries(db, clock);
            var (page, error) = await queries.ExternalCreditNoteAsync(request.DocumentN, request.RefundN, ct);
            if (page == null) throw new Rejected(error ?? Stale);
            if (page.Note.InvoiceDate != p.Today || ExternalCreditNoteRules.Request(page, request.SubmissionId) != request)
                throw new Rejected(Stale);
            if (ExternalCreditNoteRules.Validate(page, input) is { } reason)
            {
                invalid = true;
                throw new Rejected(reason);
            }

            await RegisterExternalNumberAsync(queries, p.Company.N, input.Number, page.LastNumber, ct);
            var invoice = ExternalCreditNoteRules.Create(page, input, request.SubmissionId, original, p.ActorId, p.ActorName, p.Now);
            db.Invoices.Add(invoice);
            return invoice;
        }, i => i.N, orders: true, payment: false, salePermission: PermissionCatalog.Payments.Correct, requireChangeStatus: true);
        return (result.N, result.Error, invalid);
    }
}
