using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Algara.Data.Data;
using Algara.Data.Models;
using Algara.Web.Services.Cart;
using Algara.Web.Services.Shipping;
using Microsoft.EntityFrameworkCore;

namespace Algara.Web.Services.Checkout;

// Keep the calendar and the product rules that were offered. A change to the
// catalogue or company calendar must not silently move an accepted date.
public sealed record LeadCalendar(int ManufacturingDays, int TransportDays, int CourierDays,
    int PickupDays, bool Saturday, DateOnly[] ClosedDates)
{
    public static LeadCalendar From(DeliveryTimingSettings settings) => new(settings.ManufacturingDays,
        settings.TransportDays, settings.CourierDays, settings.PickupDays, settings.Saturday,
        settings.ClosedDates.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(d => DateOnly.ParseExact(d, "yyyy-MM-dd", CultureInfo.InvariantCulture)).Distinct().Order().ToArray());

    public int DaysFor(DeliveryMethod method) => method switch
    {
        DeliveryMethod.Pickup => PickupDays,
        DeliveryMethod.OwnTransport => TransportDays,
        _ => CourierDays
    };

    public DateOnly Add(DateOnly day, int workingDays)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(workingDays);
        while (workingDays > 0)
        {
            day = day.AddDays(1);
            if (day.DayOfWeek == DayOfWeek.Sunday || !Saturday && day.DayOfWeek == DayOfWeek.Saturday ||
                Array.BinarySearch(ClosedDates, day) >= 0) continue;
            workingDays--;
        }
        return day;
    }
}

public sealed record LeadLine(int ItemN, int ProductN, int? VariantN, int Quantity, int ReadyQuantity,
    int ModelDays, bool AllowsCourier, DateOnly? ReadyBy = null)
{
    [JsonIgnore] public int ManufacturingDays => ReadyQuantity < Quantity ? ModelDays : 0;
}

public sealed record LeadEstimate(LeadCalendar Calendar, DeliveryMethod Method, List<LeadLine> Lines,
    DateOnly? ConfirmedOn, DateOnly? ExpectedBy, string? OfferTerms, DateOnly? DeliveryFrom)
{
    [JsonIgnore] public int ManufacturingDays => Lines.Count == 0 ? 0 : Lines.Max(l => l.ManufacturingDays);
    [JsonIgnore] public int DeliveryDays => Calendar.DaysFor(Method);
    [JsonIgnore] public int TotalDays => ManufacturingDays + DeliveryDays;
    [JsonIgnore] public int ReadyQuantity => Lines.Sum(l => l.ReadyQuantity);
    [JsonIgnore] public bool CanSplit => OfferTerms == null && ReadyQuantity > 0 && ManufacturingDays > 0;
    [JsonIgnore] public DeliveryMethod EarlyMethod => MethodFor(Lines.Where(l => l.ReadyQuantity > 0));
    [JsonIgnore] public DeliveryMethod LaterMethod => MethodFor(Lines.Where(l => l.ManufacturingDays > 0));
    [JsonIgnore] public int EarlyDays => Calendar.DaysFor(EarlyMethod);
    [JsonIgnore] public int LaterDeliveryDays => Calendar.DaysFor(LaterMethod);
    [JsonIgnore] public int LaterDays => ManufacturingDays + LaterDeliveryDays;
    [JsonIgnore] public DateOnly? ReadyBy => Lines.Max(l => l.ReadyBy);

    private DeliveryMethod MethodFor(IEnumerable<LeadLine> lines) =>
        Method != DeliveryMethod.OwnTransport || lines.Any(l => !l.AllowsCourier)
            ? Method : DeliveryMethod.EcontAddress; // Courier category only. The operator chooses the actual carrier.

    public string EmailText(Order order, bool splitRequested = false)
    {
        if (OfferTerms != null)
            return "\n\nСрок според приетата оферта / Agreed offer terms\n" + OfferTerms;
        var pickup = Method == DeliveryMethod.Pickup;
        var title = pickup ? "Готовност за вземане / Ready for collection" : "Очаквана доставка / Estimated delivery";
        var splitNotice = !splitRequested || !CanSplit ? "" : ExpectedBy == null
            ? "\nЗаявихте по-ранно получаване на наличните артикули. Срокът е за цялата поръчка. Преди разделяне ще съгласуваме с вас датите и сумите за двете части." +
              "\nYou requested earlier delivery or collection of the available items. The estimate covers the whole order. We’ll agree dates and amounts for both parts with you before splitting it."
            : "\nЗаявката за разделяне остава в сила. Датата е за цялата поръчка, докато съгласуваме с вас датите и сумите за двете части." +
              "\nYour split request is still open. This date covers the whole order until we agree dates and amounts for both parts with you.";
        var appointment = Method == DeliveryMethod.OwnTransport
            ? "\nДенят и часът за посещение се уточняват отделно. / We’ll arrange the date and time of the visit separately." : "";
        if (ExpectedBy == null)
            return $"\n\n{title} — " + (TotalDays switch
            {
                0 => "в деня на потвърждението / on the day the order is confirmed.",
                1 => "до 1 работен ден / within 1 working day.",
                _ => $"до {TotalDays} работни дни / within {TotalDays} working days."
            }) +
            "\nСрокът започва след потвърждение на поръчката. / The lead time starts once the order is confirmed." +
            appointment + splitNotice;
        var result = $"\n\n{title} — {ExpectedBy:dd.MM.yyyy}";
        if (ReadyBy.HasValue)
        {
            result += $"\nИзработка до / Production by {ReadyBy:dd.MM.yyyy}";
            var items = order.OrderItems.ToDictionary(i => i.N);
            foreach (var line in Lines.Where(l => l.ReadyBy.HasValue))
            {
                if (!items.TryGetValue(line.ItemN, out var item)) continue;
                var name = string.Join(" · ", new[] { item.ProductName, item.VariantName }.Where(s => !string.IsNullOrWhiteSpace(s)));
                var row = $"\n{name} × {line.Quantity - line.ReadyQuantity} — {line.ReadyBy:dd.MM.yyyy}";
                // Leave room for payment instructions and the protected outbox envelope.
                if (result.Length + row.Length > 1200) { result += "\n…"; break; }
                result += row;
            }
        }
        return result + appointment + splitNotice;
    }
}

public sealed class LeadTimes(ShopDbContext db)
{
    private DeliveryTimingSettings? settings;
    public async Task<DeliveryTimingSettings> SettingsAsync(CancellationToken ct = default) =>
        settings ??= await db.Set<DeliveryTimingSettings>().AsNoTracking().SingleOrDefaultAsync(x => x.N == 1, ct) ?? new();

    public async Task<LeadEstimate> EstimateAsync(CartSnapshot cart, DeliveryMethod method, CancellationToken ct = default)
    {
        var calendar = LeadCalendar.From(await SettingsAsync(ct));
        var lines = cart.Lines.Select(l => new LeadLine(0, l.Entry.ProductN, l.Entry.VariantN, l.Entry.Quantity,
            l.Entry.Quantity - l.ManufactureQuantity, l.Product?.ManufacturingDays ?? calendar.ManufacturingDays,
            l.Product?.AllowsCourier == true)).ToList();
        return new(calendar, method, lines, null, null, null, null);
    }

    public static LeadEstimate? Read(Order order)
    {
        if (string.IsNullOrWhiteSpace(order.TimingSnapshot)) return null;
        try
        {
            var value = JsonSerializer.Deserialize<LeadEstimate>(order.TimingSnapshot);
            if (value is not { Calendar.ClosedDates: not null, Lines.Count: > 0 } ||
                !Enum.IsDefined(value.Method) || value.Lines.Any(l => l == null || l.Quantity < 1 ||
                    l.ReadyQuantity < 0 || l.ReadyQuantity > l.Quantity || l.ModelDays is < 1 or > 180)) return null;
            return value;
        }
        catch (JsonException) { return null; }
    }

    public async Task<LeadEstimate?> ForDisplayAsync(Order order, CancellationToken ct)
    {
        if (order.Status is OrderStatus.Cancelled or OrderStatus.Delivered) return null;
        var stored = Read(order);
        if (stored != null) return stored;
        // Never invent an agreed date for an existing confirmed order.
        if (order.Status != OrderStatus.Pending && !order.InquiryOfferN.HasValue) return null;
        return await BuildAsync(order, null, null, ct);
    }

    internal async Task CaptureAsync(Order order, CancellationToken ct, LeadEstimate? source = null,
        DateOnly? revisedOn = null)
    {
        var estimate = await BuildAsync(order, source ?? Read(order), revisedOn, ct);
        order.TimingSnapshot = estimate == null ? null : JsonSerializer.Serialize(estimate);
    }

    private async Task<LeadEstimate?> BuildAsync(Order order, LeadEstimate? source, DateOnly? revisedOn, CancellationToken ct)
    {
        var method = OrderSnapshotJson.Read(order.DeliverySnapshot).Method();
        var items = order.OrderItems.Where(i => !i.IsService).OrderBy(i => i.N).ToArray();
        if (method == null || items.Length == 0) return null;
        var terms = source?.OfferTerms;
        if (terms == null && order.InquiryOfferN is int offerN)
            terms = await db.Set<InquiryOffer>().AsNoTracking().Where(o => o.N == offerN && o.InquiryN == order.InquiryN)
                .Select(o => o.Terms).SingleOrDefaultAsync(ct);
        if (terms == null && (order.InquiryOfferN.HasValue || items.Any(i => i.IndividualManufacture)))
            return null; // No numeric promise can be inferred for a custom specification.
        var calendar = source?.Calendar ?? LeadCalendar.From(await SettingsAsync(ct));
        var ids = items.Select(i => i.ProductN).Distinct().ToArray();
        var models = await db.Products.AsNoTracking().Where(p => ids.Contains(p.N))
            .Select(p => new { p.N, p.ManufacturingDays, p.AllowsCourier }).ToDictionaryAsync(p => p.N, ct);
        var lines = new List<LeadLine>();
        foreach (var item in items)
        {
            var original = source?.Lines.FirstOrDefault(l => l.ItemN == item.N && l.ProductN == item.ProductN && l.VariantN == item.VariantN)
                ?? source?.Lines.FirstOrDefault(l => l.ProductN == item.ProductN && l.VariantN == item.VariantN);
            var model = models.GetValueOrDefault(item.ProductN);
            var ready = Math.Clamp(OrderSplitService.ReadyQuantity(item), 0, item.Quantity);
            lines.Add(new(item.N, item.ProductN, item.VariantN, item.Quantity, ready,
                original?.ModelDays ?? model?.ManufacturingDays ?? calendar.ManufacturingDays,
                original?.AllowsCourier ?? model?.AllowsCourier == true, original?.ReadyBy));
        }
        var confirmed = order.ConfirmedAtUtc.HasValue ? OrderTime.Day(order.ConfirmedAtUtc.Value) : (DateOnly?)null;
        return Calculate(calendar, method.Value, lines, confirmed, terms, revisedOn);
    }

    internal static DateOnly? SplitDeadline(LeadEstimate original, IReadOnlyCollection<OrderItem> goods,
        IReadOnlyDictionary<int, int> quantities, DeliveryMethod method, bool separated, DateOnly splitOn)
    {
        if (original.OfferTerms != null || !original.ConfirmedOn.HasValue) return null;
        var lines = new List<LeadLine>();
        foreach (var item in goods)
        {
            var moved = quantities.GetValueOrDefault(item.N);
            var quantity = separated ? moved : item.Quantity - moved;
            if (quantity == 0) continue;
            var line = original.Lines.FirstOrDefault(l => l.ItemN == item.N);
            if (line == null) return null;
            var ready = separated ? moved : OrderSplitService.ReadyQuantity(item) - moved;
            lines.Add(line with { Quantity = quantity, ReadyQuantity = ready });
        }
        return Calculate(original.Calendar, method, lines, original.ConfirmedOn, revisedOn: splitOn).ExpectedBy;
    }

    internal static LeadEstimate Calculate(LeadCalendar calendar, DeliveryMethod method, List<LeadLine> lines,
        DateOnly? confirmed, string? terms = null, DateOnly? revisedOn = null)
    {
        if (!confirmed.HasValue || terms != null)
            return new(calendar, method, lines, confirmed, null, terms, null);
        var start = revisedOn ?? confirmed.Value;
        var deliveryFrom = start;
        var dated = new List<LeadLine>();
        foreach (var line in lines)
        {
            DateOnly? ready = line.ManufacturingDays == 0 ? null : line.ReadyBy ?? calendar.Add(start, line.ManufacturingDays);
            if (ready > deliveryFrom) deliveryFrom = ready.Value;
            dated.Add(line with { ReadyBy = ready });
        }
        return new(calendar, method, dated, confirmed, calendar.Add(deliveryFrom, calendar.DaysFor(method)), null, deliveryFrom);
    }
}
