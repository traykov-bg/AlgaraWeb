using System.Security.Claims;
using Algara.Data.Models;
using Algara.Identity.Authorization;
using Algara.Web.ViewModels.Admin;
using Microsoft.EntityFrameworkCore;

namespace Algara.Web.Services.Warehouse;

public sealed partial class WarehousePostingService
{
    internal Task<(int N, string? Error)> DecideHandoverReviewAsync(HandoverReviewRequest request,
        ClaimsPrincipal actor, CancellationToken ct) =>
        WriteCoreAsync<HandoverReview>(request.CompanyN, actor, ct, async p =>
        {
            if (request.SubmissionId == Guid.Empty || request.OrderN <= 0 ||
                request.Action is not ("Leave" or "Reopen" or "Defer") ||
                string.IsNullOrWhiteSpace(request.Reason) || request.Reason.Length > 400)
                throw new Rejected("Изберете решение и посочете основание до 400 знака.");
            var reason = request.Reason.Trim();
            var prior = await db.HandoverReviews.AsNoTracking()
                .SingleOrDefaultAsync(r => r.SubmissionId == request.SubmissionId, ct);
            if (prior != null)
            {
                if (prior.ActorId != p.ActorId || prior.CompanyN != p.Company.N || prior.OrderN != request.OrderN ||
                    prior.Action != request.Action || prior.Reason != reason) throw new Rejected(Reused);
                return prior;
            }

            var evidence = await new SalesQueries(db, clock).ReviewEvidenceAsync(p.Company.N, request.OrderN, ct);
            if (evidence == null || evidence.Entry.ReceiptN.HasValue || evidence.Version != request.Version ||
                !HandoverReviewQueue.Accepts(evidence.Entry.Decision, evidence.Plan?.Kind, request.Action))
                throw new Rejected("Данните или решението са променени. Проверете поръчката отново.");

            var review = new HandoverReview
            {
                CompanyN = p.Company.N, OrderN = request.OrderN, Action = request.Action,
                Reason = reason, SubmissionId = request.SubmissionId, ActorId = p.ActorId, ActorName = p.ActorName
            };
            db.HandoverReviews.Add(review);
            return review;
        }, r => r.N, PermissionCatalog.Sales.View, PermissionCatalog.Orders.View, PermissionCatalog.Sales.Handover);
}
