using System.Globalization;
using System.Text.Json;
using Algara.Data.Models;
using Algara.Web.ViewModels.Admin;

namespace Algara.Web.Services.Warehouse;

// The timestamp of a status change is a suggestion, never a delivery date in its own right.
internal static class HandoverDateRules
{
    internal const string Action = "DeliveryDateConfirmed";
    internal const string FinancialReview = "Преди потвърждение сверете остатъка и падежа по поръчката.";
    internal const string InvalidDate = "Проверете датата на получаване. Тя трябва да е между предаването и днешния ден включително.";

    internal sealed record StatusEvent(long N, string Action, OrderStatus Status, DateTime OccurredAtUtc);

    internal static HandoverDateReview? Review(Order order, HandoverReviewQueue.Entry entry, decimal paid,
        IReadOnlyList<StatusEvent> history, DateOnly today)
    {
        if (entry.Done || order.Status != OrderStatus.Delivered || order.DeliveredOn != null) return null;
        var earliest = OrderTime.Day(order.CreatedAt);
        if (entry.Handover is DateOnly issue && issue > earliest) earliest = issue;
        if (entry.Shipped is DateTime shipped && OrderTime.Day(shipped) > earliest) earliest = OrderTime.Day(shipped);

        // Only suggest an event from the current handover. Never infer receipt from a payment.
        var last = history.LastOrDefault(e => e.Action is "StatusChanged" or "HandoverCancelled");
        DateOnly? proposed = null;
        int? seconds = null;
        if (last is { Action: "StatusChanged", Status: OrderStatus.Delivered } &&
            (entry.Shipped == null || last.OccurredAtUtc >= entry.Shipped))
        {
            var day = OrderTime.Day(last.OccurredAtUtc);
            if (day >= earliest && day <= today)
            {
                proposed = day;
                if (entry.Shipped is DateTime sent && (last.OccurredAtUtc - sent).TotalSeconds <= int.MaxValue)
                    seconds = (int)Math.Round((last.OccurredAtUtc - sent).TotalSeconds);
            }
        }
        var problem = order.PaymentDueOn != null || order.AmountDue != paid ? FinancialReview :
            earliest > today ? "Проверете датата на предаване. Тя е след днешния ден." : null;
        return new(earliest, today, proposed, proposed.HasValue ? last!.N : null, seconds, null, problem);
    }

    internal static bool Valid(string? source, DateOnly? date, string? reason, bool verified) =>
        verified && !string.IsNullOrWhiteSpace(reason) && reason.Length <= 500 &&
        (source == "Event" && date == null || source == "Other" && date != null);

    internal static DateOnly? Resolve(HandoverDateReview review, HandoverDateRequest request)
    {
        if (review.Problem != null || !Valid(request.Source, request.DeliveredOn, request.Reason, request.Verified))
            return null;
        var date = request.Source == "Event" ? review.Proposed : request.DeliveredOn;
        return date >= review.Earliest && date <= review.Today ? date : null;
    }

    internal static bool TryParse(string? value, out DateOnly? day)
    {
        day = null;
        if (value == null) return true;
        if (!DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            return false;
        day = date;
        return true;
    }

    internal sealed record Confirmation(Guid SubmissionId, int CompanyN, string ActorName, string Source,
        long? EventN, DateOnly? PreviousDeliveredOn, DateOnly DeliveredOn, string Reason)
    {
        internal bool Matches(HandoverDateRequest request) =>
            SubmissionId == request.SubmissionId && CompanyN == request.CompanyN && Reason == request.Reason.Trim() &&
            Source == request.Source && (Source == "Event" ? EventN.HasValue : DeliveredOn == request.DeliveredOn);

        internal string Summary(bool showNotes)
        {
            var date = $"Дата на доставка · липсва → {DeliveredOn:dd.MM.yyyy} г.";
            if (!showNotes) return date;
            var source = EventN is long id ? $"Събитие №{id}" : "Друг източник";
            return $"{date} {source} · {Reason}";
        }

        internal static Confirmation? Read(string? json)
        {
            if (json == null) return null;
            try { return JsonSerializer.Deserialize<Confirmation>(json); }
            catch (JsonException) { return null; }
        }
    }
}
