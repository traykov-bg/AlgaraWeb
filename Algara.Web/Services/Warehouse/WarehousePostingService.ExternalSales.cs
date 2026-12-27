using System.Security.Claims;
using System.Text.Json;
using Algara.Data.Models;
using Algara.Identity.Authorization;
using Microsoft.EntityFrameworkCore;

namespace Algara.Web.Services.Warehouse;

public sealed partial class WarehousePostingService
{
    public async Task<(int InvoiceN, string? Error, bool InvalidInput)> RegisterExternalSaleAsync(
        ExternalSaleRequest request, ExternalSaleInput input, PreparedPrivateDocument original,
        ClaimsPrincipal actor, CancellationToken ct)
    {
        var invalid = false;
        var result = await WriteCoreAsync<Invoice>(request.CompanyN, actor, ct, async p =>
        {
            if (request.SubmissionId == Guid.Empty || original.Contents.Length is <= 0 or > PrivateDocumentUploads.MaxBytes ||
                PrivateDocumentUploads.ContentType(original.Extension) == null)
                throw new Rejected(Stale);

            var previous = await db.Invoices.AsNoTracking().Where(i => i.SubmissionId == request.SubmissionId)
                .Include(i => i.Receipts).ThenInclude(r => r.ExternalFile)
                .Include(i => i.History).AsSplitQuery().SingleOrDefaultAsync(ct);
            if (previous != null)
            {
                var history = previous.History.SingleOrDefault(h => h.Action == "ExternalSaleRegistered");
                if (previous.ActorId != p.ActorId || previous.CompanyN != p.Company.N ||
                    previous.Direction != DocumentDirection.Outgoing || previous.InvoiceTypeN != InvoiceType.Sale ||
                    previous.Receipts.SingleOrDefault(r => r.DocumentN == request.ReceiptN)?.ExternalFile is not { } saved ||
                    Path.GetExtension(saved.FileName) != original.Extension ||
                    !saved.Contents.AsSpan().SequenceEqual(original.Contents) || history?.Details == null)
                    throw new Rejected(Reused);
                using var details = JsonDocument.Parse(history.Details);
                if (!details.RootElement.TryGetProperty("SubmissionFingerprint", out var fingerprint) ||
                    fingerprint.GetString() != ExternalSaleRules.SubmissionFingerprint(input))
                    throw new Rejected(Reused);
                return previous;
            }

            var queries = new SalesQueries(db, clock);
            var page = await queries.ExternalSaleAsync(request.ReceiptN, request.RecipientN, null, request.MethodN, ct)
                ?? throw new Rejected("Разписката вече не е достъпна за свързване. Проверете издадените фактури.");
            if (ExternalSaleRules.BlockReason(page) is { } reason) throw new Rejected(reason);
            if (page.Draft.InvoiceDate != p.Today || ExternalSaleRules.Request(page, request.SubmissionId) != request)
                throw new Rejected(Stale);

            var (sale, error) = ExternalSaleRules.Review(page, input);
            if (sale == null)
            {
                invalid = true;
                throw new Rejected(error!);
            }
            await RegisterExternalNumberAsync(queries, p.Company.N, input.Number, sale.LastNumber!.Value, ct);
            var invoice = ExternalSaleRules.Create(sale, input, request.SubmissionId, original, p.ActorId, p.ActorName, p.Now);
            db.Invoices.Add(invoice);
            return invoice;
        }, invoice => invoice.N, orders: true, payment: false, salePermission: PermissionCatalog.Orders.ChangeStatus);
        return (result.N, result.Error, invalid);
    }
}
