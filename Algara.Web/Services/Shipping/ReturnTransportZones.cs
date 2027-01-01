using System.Globalization;
using Algara.Identity.Models;

namespace Algara.Web.Services.Shipping;

internal static class ReturnTransportZones
{
    // Store names as they were published. Customer documents must not consult
    // today's settlement directory to interpret an old list of EKATTE codes.
    internal static string Describe(IEnumerable<Settlement> places,
        IReadOnlyDictionary<(string Region, string Municipality), int>? sizes = null)
    {
        var bg = StringComparer.Create(CultureInfo.GetCultureInfo("bg-BG"), ignoreCase: true);
        var areas = places.GroupBy(p => (p.Region, p.Municipality))
            .OrderBy(g => g.Key.Region, bg).ThenBy(g => g.Key.Municipality, bg);
        return string.Join(" • ", areas.Select(area =>
        {
            if (area.Count() > 1 && sizes?.GetValueOrDefault(area.Key) == area.Count())
                return $"всички населени места в общ. {area.Key.Municipality}, обл. {area.Key.Region}";
            var names = area.OrderBy(p => p.Name, bg).ThenBy(p => p.Code, StringComparer.Ordinal)
                .Select(p => $"{p.Type} {p.Name}");
            return $"{string.Join(", ", names)} (общ. {area.Key.Municipality}, обл. {area.Key.Region})";
        }));
    }

    // Shared by the public page and the frozen 2.5 edition in the confirmation PDF.
    internal static IReadOnlyList<string> Terms25(ReturnTransportTariff? tariff)
    {
        if (tariff is not { InsideFee: decimal inside, OutsideFee: decimal outside } ||
            string.IsNullOrWhiteSpace(tariff.ZoneDescription))
            return ["При отказ от обемни мебели, които не могат да се върнат по обичайния пощенски ред, поемаме разходите за връщането им."];

        static string Price(decimal amount) => amount == 0 ? "безплатно" :
            amount.ToString("F2", CultureInfo.GetCultureInfo("bg-BG")) + " € с ДДС";

        return [
            $"Вземане с транспорт на Алгара от един адрес — {Price(inside)}. Тази цена важи за {tariff.ZoneDescription}.",
            $"За останалите населени места в България — {Price(outside)} за едно вземане от един адрес."
        ];
    }
}
