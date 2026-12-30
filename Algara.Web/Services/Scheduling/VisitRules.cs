using System.Text.Json;
using Algara.Data.Models;
using Algara.Web.Services.Checkout;
using Algara.Web.Services.Payments;
using Algara.Web.Services.Shipping;

namespace Algara.Web.Services.Scheduling;

public sealed class VisitForm
{
    public int? VisitN { get; set; }
    public int OrderN { get; set; }
    public string? Version { get; set; }
    public string? OrderVersion { get; set; }
    public Guid SubmissionId { get; set; }
    public bool Delivery { get; set; }
    public bool Assembly { get; set; }
    public DateOnly? Date { get; set; }
    public TimeOnly? ArrivalFrom { get; set; }
    public TimeOnly? ArrivalTo { get; set; }
    public int? TeamN { get; set; }
    public List<int> MemberNs { get; set; } = [];
    public bool Confirmed { get; set; }
    public bool CustomerAgreed { get; set; }
    public string? Note { get; set; }
    public string? OverrideReason { get; set; }
}

public sealed record VisitResult(int? VisitN, string? Field = null, string? Error = null)
{
    public bool Success => Error == null;
    public IReadOnlyList<int> Conflicts { get; init; } = [];
    public static VisitResult Invalid(string error, string? field = null) => new(null, field, error);
}

public static class VisitRules
{
    private sealed record Destination(int Method, string SettlementCode, string City, string PostalCode, string Address, string AddressDetails);

    private static Destination? ReadDestination(string? snapshot)
    {
        if (string.IsNullOrWhiteSpace(snapshot)) return null;
        try
        {
            using var json = JsonDocument.Parse(snapshot);
            var root = json.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("Method", out var method) ||
                method.ValueKind != JsonValueKind.Number || !method.TryGetInt32(out var value)) return null;
            string Text(string key) => root.TryGetProperty(key, out var field) && field.ValueKind == JsonValueKind.String
                ? field.GetString()!.Trim() : "";
            return new(value, Text("SettlementCode"), Text("City"), Text("PostalCode"), Text("Address"), Text("AddressDetails"));
        }
        catch (JsonException) { return null; }
    }

    public static bool NeedsDelivery(Order order) => order.OrderItems.Any(OrderServiceLines.IsDelivery) &&
        ReadDestination(order.DeliverySnapshot)?.Method == (int)DeliveryMethod.OwnTransport;

    public static bool DeliveryDestinationChanged(string? previous, string? current)
    {
        if (previous == current) return false;
        var before = ReadDestination(previous);
        var after = ReadDestination(current);
        return before == null || after == null || before != after;
    }

    public static bool NeedsAssembly(Order order) =>
        order.OrderItems.Any(i => i.IsService && i.ServiceRole == ServiceProductRoles.Assembly);

    public static bool AllowedStatus(Order order, bool delivery, bool existingDelivery = false) =>
        order.Status is OrderStatus.Confirmed or OrderStatus.Shipped ||
        order.Status == OrderStatus.Delivered && (!delivery || existingDelivery);

    // Replenished ordinary backorders need a live stock check before final agreement.
    public static bool IsReady(Order order) =>
        order.Status is OrderStatus.Shipped or OrderStatus.Delivered ||
        order.OrderItems.Where(i => !i.IsService).All(i => i.IndividualManufacture
            ? i.ReadyQuantity >= i.Quantity
            : i.DeductedQuantity >= i.Quantity);

    public static decimal DepositShortfall(Order order, decimal paid) =>
        order.Status == OrderStatus.Confirmed && order.DepositRecheckRequired
            ? Math.Max(0m, PaymentRules.Deposit(order, order.DepositExempt == true) - paid)
            : 0m;

    public static VisitResult? Validate(VisitForm form, DateOnly today)
    {
        if (form.OrderN <= 0 || form.VisitN is <= 0 || (!form.VisitN.HasValue && form.SubmissionId == Guid.Empty))
            return VisitResult.Invalid("ScheduleInvalidRequest");
        if (!form.Delivery && !form.Assembly)
            return VisitResult.Invalid("ScheduleWorkUnavailable", nameof(form.Delivery));
        if (form.Date == null || form.Date.Value.Year is < 2 or > 9998)
            return VisitResult.Invalid("ScheduleDateRequired", nameof(form.Date));
        if (form.Date < today)
            return VisitResult.Invalid("ScheduleDatePast", nameof(form.Date));
        if (form.ArrivalFrom.HasValue != form.ArrivalTo.HasValue || form.Confirmed && form.ArrivalFrom == null ||
            form.ArrivalFrom?.Ticks % TimeSpan.TicksPerSecond > 0 ||
            form.ArrivalTo?.Ticks % TimeSpan.TicksPerSecond > 0)
            return VisitResult.Invalid("ScheduleWindowInvalid", form.ArrivalFrom == null ? nameof(form.ArrivalFrom) : nameof(form.ArrivalTo));
        if (form.ArrivalFrom >= form.ArrivalTo)
            return VisitResult.Invalid("ScheduleEndAfterStart", nameof(form.ArrivalTo));
        if (form.Confirmed && !form.TeamN.HasValue)
            return VisitResult.Invalid("ScheduleTeamRequired", nameof(form.TeamN));
        if (form.MemberNs == null || form.MemberNs.Any(n => n <= 0) ||
            form.MemberNs.Distinct().Count() != form.MemberNs.Count)
            return VisitResult.Invalid("ScheduleMembersInactive", nameof(form.MemberNs));
        if (form.Confirmed && form.MemberNs.Count == 0)
            return VisitResult.Invalid("ScheduleMembersRequired", nameof(form.MemberNs));
        if (form.Confirmed && !form.CustomerAgreed)
            return VisitResult.Invalid("ScheduleAgreementRequired", nameof(form.CustomerAgreed));
        if (form.Note?.Length > 1000)
            return VisitResult.Invalid("ScheduleNoteTooLong", nameof(form.Note));
        if (form.OverrideReason?.Length > 1000)
            return VisitResult.Invalid("ScheduleReasonTooLong", nameof(form.OverrideReason));
        return null;
    }
}
