using System.Security.Claims;
using System.Text.Json;
using Algara.Data.Models;
using Algara.Identity.Authorization;
using Algara.Web.ViewModels.Admin;
using Microsoft.EntityFrameworkCore;

namespace Algara.Web.Services.Warehouse;

public sealed partial class WarehousePostingService
{
    internal Task<(int N, string? Error)> ConfirmHandoverDateAsync(HandoverDateRequest request,
        ClaimsPrincipal actor, CancellationToken ct) =>
        WriteCoreAsync<Order>(request.CompanyN, actor, ct, async p =>
        {
            if (request.SubmissionId == Guid.Empty || request.OrderN <= 0 ||
                !HandoverDateRules.Valid(request.Source, request.DeliveredOn, request.Reason, request.Verified))
                throw new Rejected("Проверете датата, основанието и потвърждението.");

            // This order is already delivered. Do not replay a status transition, terms or notifications.
            var order = await db.Orders.SingleOrDefaultAsync(o => o.N == request.OrderN, ct)
                ?? throw new Rejected(Stale);
            var prior = await db.Set<OrderEvent>().Where(e => e.OrderN == request.OrderN && e.Action == HandoverDateRules.Action)
                .Select(e => new { e.ActorId, e.Details }).ToArrayAsync(ct);
            foreach (var e in prior)
            {
                var saved = HandoverDateRules.Confirmation.Read(e.Details);
                if (saved?.SubmissionId != request.SubmissionId) continue;
                if (e.ActorId != p.ActorId || !saved.Matches(request) || saved.DeliveredOn != order.DeliveredOn)
                    throw new Rejected(Reused);
                return order;
            }

            var evidence = await new SalesQueries(db, clock).ReviewEvidenceAsync(p.Company.N, order.N, ct);
            if (evidence?.DeliveryDate is not { } review || evidence.Version != request.Version ||
                order.Status != OrderStatus.Delivered || order.DeliveredOn != null || evidence.Entry.Done)
                throw new Rejected("Данните по поръчката са променени. Проверете я отново.");
            if (HandoverDateRules.Resolve(review, request) is not DateOnly day)
                throw new Rejected(HandoverDateRules.InvalidDate);

            var confirmation = new HandoverDateRules.Confirmation(request.SubmissionId, p.Company.N, p.ActorName,
                request.Source, request.Source == "Event" ? review.EventN : null, order.DeliveredOn, day, request.Reason.Trim());
            var details = JsonSerializer.Serialize(confirmation, DateEventJson);
            if (details.Length > 4000) throw new Rejected("Съкратете основанието за потвърждение.");
            order.DeliveredOn = day;
            order.RecordUpdate(p.ActorId, p.Now);
            db.Set<OrderEvent>().Add(new OrderEvent
            {
                OrderN = order.N, Status = order.Status, Action = HandoverDateRules.Action,
                ActorId = p.ActorId, OccurredAtUtc = p.Now, Details = details
            });
            return order;
        }, o => o.N, PermissionCatalog.Sales.View, PermissionCatalog.Orders.View, PermissionCatalog.Sales.Handover,
            PermissionCatalog.Orders.ChangeStatus);

    // Keep Bulgarian notes in the existing 4000-character event payload without six-character escapes.
    private static readonly JsonSerializerOptions DateEventJson = new()
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.Create(System.Text.Unicode.UnicodeRanges.All)
    };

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
