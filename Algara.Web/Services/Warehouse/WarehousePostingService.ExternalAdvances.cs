using System.Security.Claims;
using Algara.Data.Models;
using Algara.Identity.Authorization;
using Microsoft.EntityFrameworkCore;

namespace Algara.Web.Services.Warehouse;

public sealed partial class WarehousePostingService
{
    public Task<(int InvoiceN, string? Error)> RegisterExternalAdvanceAsync(ExternalAdvanceRequest request,
        string number, DateOnly invoiceDate, string? amount, PreparedPrivateDocument original,
        ClaimsPrincipal actor, CancellationToken ct) =>
        WriteCoreAsync<Invoice>(request.CompanyN, actor, ct, async p =>
        {
            if (request.SubmissionId == Guid.Empty || original.Contents.Length is <= 0 or > PrivateDocumentUploads.MaxBytes ||
                PrivateDocumentUploads.ContentType(original.Extension) == null)
                throw new Rejected(Stale);
            if (ExternalAdvanceRules.Validate(request, number, invoiceDate, amount) is { } error)
                throw new Rejected(error);

            var previous = await db.Invoices.AsNoTracking().Where(i => i.SubmissionId == request.SubmissionId)
                .Include(i => i.Details!).ThenInclude(a => a.AdvanceFile).SingleOrDefaultAsync(ct);
            if (previous != null)
            {
                if (previous.ActorId != p.ActorId || previous.CompanyN != p.Company.N ||
                    previous.Number != number || previous.InvoiceDate != invoiceDate ||
                    previous.InvoiceTypeN != InvoiceType.Advance || previous.Details?.PaymentN != request.Payment.N || previous.TotalAmount != request.Payment.Amount ||
                    previous.Details.AdvanceFile is not { } saved || Path.GetExtension(saved.FileName) != original.Extension ||
                    !saved.Contents.AsSpan().SequenceEqual(original.Contents))
                    throw new Rejected(Reused);
                return previous;
            }

            var queries = new SalesQueries(db, clock);
            var page = await queries.ExternalAdvanceAsync(request.Payment.N, request.RecipientN, null, null, ct)
                ?? throw new Rejected("Плащането вече не е достъпно за свързване. Проверете фактурите по поръчката.");
            if (ExternalAdvanceRules.BlockReason(page) is { } reason) throw new Rejected(reason);
            if (page.Draft.InvoiceDate != p.Today ||
                ExternalAdvanceRules.Request(page, request.SubmissionId) != request)
                throw new Rejected(Stale);

            await RegisterExternalNumberAsync(queries, p.Company.N, number, page.Draft.LastNumber!.Value, ct);

            var invoice = ExternalAdvanceRules.Create(page, request.SubmissionId, number, invoiceDate, original,
                p.ActorId, p.ActorName, p.Now);
            db.Invoices.Add(invoice);
            return invoice;
        }, invoice => invoice.N, orders: true, payment: false, salePermission: PermissionCatalog.Orders.ChangeStatus);

    // All external documents share the issued series. The increment and the original
    // are committed together, so even a failed attachment insert leaves the series intact.
    private async Task RegisterExternalNumberAsync(SalesQueries queries, int companyN, string number,
        long last, CancellationToken ct)
    {
        if (await queries.InvoiceNumberTakenAsync(companyN, number, ct))
            throw new Rejected($"№{number} вече е използван за фактура или известие на фирмата.");
        var updated = ExternalAdvanceRules.LastNumberAfterRegistration(last, number);
        if (updated > last && await db.InvoiceNumbers
            .Where(c => c.CompanyN == companyN && c.N == InvoiceNumber.Issued && c.LastNumber == last)
            .ExecuteUpdateAsync(set => set.SetProperty(c => c.LastNumber, updated), ct) != 1)
            throw new Rejected(Stale);
    }
}
