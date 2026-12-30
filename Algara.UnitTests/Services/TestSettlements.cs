using Algara.UnitTests.Controllers;
using Algara.Web.Services.Shipping;
using PlaceRow = Algara.Identity.Models.Settlement;

namespace Algara.UnitTests.Services;

internal static class TestSettlements
{
    // Small isolated examples for delivery and carrier tests. The full directory is seeded by the SQL migration.
    private static readonly Settlement[] Sample =
    [
        new("00014", "с.", "Абланица", "Хаджидимово", "Благоевград", "Ablanitsa"),
        new("00028", "с.", "Абланица", "Ловеч", "Ловеч", "Ablanitsa"),
        new("02693", "с.", "Баня", "Разлог", "Благоевград", "Banya"),
        new("02703", "с.", "Баня", "Несебър", "Бургас", "Banya"),
        new("02717", "с.", "Баня", "Панагюрище", "Пазарджик", "Banya"),
        new("02720", "гр.", "Баня", "Карлово", "Пловдив", "Banya"),
        new("02734", "с.", "Баня", "Нова Загора", "Сливен", "Banya"),
        new("02810", "с.", "Бата", "Поморие", "Бургас", "Bata"),
        new("07079", "гр.", "Бургас", "Бургас", "Бургас", "Burgas"),
        new("07572", "с.", "Бъта", "Панагюрище", "Пазарджик", "Bata"),
        new("10135", "гр.", "Варна", "Варна", "Варна", "Varna"),
        new("14218", "гр.", "Габрово", "Габрово", "Габрово", "Gabrovo"),
        new("56784", "гр.", "Пловдив", "Пловдив", "Пловдив", "Plovdiv"),
        new("63427", "гр.", "Русе", "Русе", "Русе", "Ruse"),
        new("68134", "гр.", "София", "Столична", "София (столица)", "Sofia"),
        new("68850", "гр.", "Стара Загора", "Стара Загора", "Стара Загора", "Stara Zagora"),
    ];

    public static Settlement Find(string code) => Sample.Single(p => p.Code == code);

    public static SettlementDirectory Instance { get; } = Create(Sample);

    public static SettlementDirectory Create(IEnumerable<Settlement> places) => new(new StaffAccessTestContext
    {
        Settlements = StaffAccessTestContext.CreateSet(places.Select(p => new PlaceRow
        {
            Code = p.Code, Type = p.Type, Name = p.Name, Municipality = p.Municipality, Region = p.Region, LatinName = p.LatinName
        }))
    });
}
