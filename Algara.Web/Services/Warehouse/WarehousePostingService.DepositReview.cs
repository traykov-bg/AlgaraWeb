using System.Security.Claims;
using System.Text.Json;
using Algara.Data.Models;
using Algara.Identity.Authorization;
using Algara.Web.ViewModels.Admin;
using Microsoft.EntityFrameworkCore;

namespace Algara.Web.Services.Warehouse;

public sealed partial class WarehousePostingService
{
    public Task<(int N, string? Error)> ResolveDepositReviewAsync(DepositReviewRequest request,
        ClaimsPrincipal actor, CancellationToken ct) =>
        WriteCoreAsync<DepositReview>(request.CompanyN, actor, ct, async p =>
        {
            if (request.SubmissionId == Guid.Empty || request.Period.Day != 1 || request.Period > p.Today ||
                request.OrderN <= 0) throw new Rejected(Stale);
            var choices = JsonSerializer.Serialize(request.Choices);
            var prior = await db.DepositReviews.AsNoTracking()
                .SingleOrDefaultAsync(r => r.SubmissionId == request.SubmissionId, ct);
            if (prior != null)
            {
                if (prior.ActorId != p.ActorId || prior.CompanyN != p.Company.N || prior.OrderN != request.OrderN ||
                    prior.Period != request.Period || prior.Reopened != request.Reopen || prior.Choices != choices ||
                    prior.Settlement != request.Settlement || prior.Note != request.Note ||
                    prior.RefundDate != request.RefundDate || prior.RefundAmount != request.RefundAmount)
                    throw new Rejected(Reused);
                return prior;
            }
            if (p.Today != request.ReviewedOn || await WarehouseCutover.ActiveCompanyAsync(db, ct) != p.Company.N)
                throw new Rejected(Stale);
            if (await db.SalesReports.AnyAsync(r => r.CompanyN == p.Company.N &&
                    r.Period == request.Period && !r.IsSingle, ct))
                throw new Rejected("Месецът вече е приключен. Решенията са заключени.");

            var draft = await new SalesQueries(db, clock).ReportDraftAsync(p.Company, request.Period, p.Today, ct, request.OrderN);
            var state = draft.DepositReviews.SingleOrDefault(r => r.OrderN == request.OrderN);
            if (draft.Version != request.Version || state == null || state.Resolved != request.Reopen ||
                draft.ReviewContext is not { } context)
                throw new Rejected("Данните или решението са променени. Проверете обновения преглед.");

            if (!context.CanResolve && !request.Reopen)
                throw new Rejected("Преди решението проверете свързаните плащания и документи по поръчката.");
            var last = context.Receipt is { } receipt && receipt.Day < draft.Through ? receipt.Day : draft.Through;
            if (SalesReportRules.ReviewError(request, context.Payments, last) is { } error)
                throw new Rejected(error);
            var entry = new DepositReview
            {
                CompanyN = p.Company.N, OrderN = request.OrderN, Period = request.Period,
                SubmissionId = request.SubmissionId, ActorId = p.ActorId, ActorName = p.ActorName,
                Fingerprint = state.Fingerprint, Reopened = request.Reopen, Choices = choices,
                Settlement = request.Settlement, Note = request.Note, RefundDate = request.RefundDate,
                RefundAmount = request.RefundAmount, Snapshot = JsonSerializer.Serialize(context)
            };
            db.DepositReviews.Add(entry);
            return entry;
        }, r => r.N, PermissionCatalog.Sales.View, PermissionCatalog.Sales.Report);
}
