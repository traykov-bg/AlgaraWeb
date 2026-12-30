using Algara.Web.Controllers;
using Algara.Web.Services.Checkout;
using Algara.Web.Services.Scheduling;
using Algara.Web.Services.Shipping;
using Algara.Web.ViewModels.Admin;
using Microsoft.AspNetCore.Mvc;

namespace Algara.UnitTests.Services;

public class SettlementDirectoryTests
{
    private static SettlementDirectory Directory => TestSettlements.Instance;

    [Theory]
    [InlineData("  гр. Пловдив ", "56784")]
    [InlineData("Sofia", "68134")]
    [InlineData("с. Баня, общ. Разлог", "02693")]
    [InlineData("Баня Карлово", "02720")]
    [InlineData("00014", "00014")]
    public async Task DirectorySearchPreservesTheOfficialCode(string query, string code)
    {
        var match = (await Directory.SearchAsync(query)).First();
        Assert.Equal(code, match.Code);
        Assert.Equal(match, (await Directory.LookupAsync(code))!.Place);
        Assert.Contains(match, await Directory.SearchAsync(match.Label));
        Assert.Null(match.PostalCode);
    }

    [Fact]
    public async Task SearchAndSelectionNeverNeedACarrierOrCart()
    {
        var controller = new ShippingController(null!, null!, Directory);
        Assert.IsType<JsonResult>(await controller.Settlements("Баня"));
        var results = (await Directory.SearchAsync("Banya")).Where(x => x.Name == "Баня").ToList();
        Assert.Equal(5, results.Select(x => x.Code).Distinct().Count());
        Assert.Equal(5, results.Select(x => x.Label).Distinct().Count());
        Assert.Contains(await Directory.SearchAsync(null), s => s.Name == "Пловдив");
        Assert.Null(await Directory.LookupAsync("2693"));
        Assert.Null(await Directory.LookupAsync("99999"));
        Assert.Empty(await Directory.SearchAsync(new string('x', 500)));
        Assert.InRange((await Directory.SearchAsync("Г")).Count, 1, 20);
    }

    [Fact]
    public async Task AdminPickerShowsTheEntireMunicipalityAndUsesTheCurrentDatabaseRows()
    {
        var rows = Enumerable.Range(1, 134).Select(i =>
            new Settlement(i.ToString("D5"), "с.", $"Село {i}", "Габрово", "Габрово", $"Selo {i}")).ToList();
        var directory = TestSettlements.Create(rows);
        Assert.Equal("Габрово", Assert.Single(await directory.RegionsAsync()));
        var (municipalities, initial) = await directory.BrowseAsync("Габрово", null, null);
        Assert.Empty(initial);
        Assert.Equal("Габрово", Assert.Single(municipalities));
        Assert.Equal(134, (await directory.BrowseAsync("Габрово", "Габрово", null)).Places.Count);
        Assert.Equal(20, (await directory.SearchAsync("Село")).Count);
        rows[0] = rows[0] with { Name = "Ново име" };
        Assert.Equal("Ново име", (await directory.LookupAsync("00001"))!.Place.Name);
        Assert.Equal("00001", Assert.Single(await directory.SearchAsync("Ново")).Code);
        var selected = await directory.FindManyAsync(["00001", "00001", "00002", "99999", "1234", "0001a"]);
        Assert.Equal(2, selected.Count);
        Assert.Equal("Ново име", selected["00001"].Name);
    }

    [Fact]
    public async Task AdminSearchRespectsParentFiltersAndKeepsSameNamedPlacesDistinct()
    {
        Assert.Empty((await Directory.BrowseAsync(null, null, null)).Places);
        Assert.Empty((await Directory.BrowseAsync(null, null, "Б")).Places);
        Assert.Empty((await Directory.BrowseAsync("Пловдив", "Разлог", "Баня")).Places);
        Assert.Empty((await Directory.BrowseAsync(null, "Разлог", "Баня")).Places);
        Assert.Empty((await Directory.BrowseAsync("Неизвестна", null, "Пловдив")).Places);
        Assert.Empty((await Directory.BrowseAsync("Пловдив", "Пловдив", new string('0', 121))).Places);
        var results = (await Directory.BrowseAsync(null, null, "Banya")).Places;
        Assert.Equal(5, results.Count(p => p.Name == "Баня"));
        Assert.Equal("02693", Assert.Single((await Directory.BrowseAsync(null, null, "02693")).Places).Code);
        Assert.Equal("02720", Assert.Single((await Directory.BrowseAsync("Пловдив", "Карлово", "Баня")).Places).Code);
        Assert.Equal("56784", Assert.Single((await Directory.BrowseAsync("Пловдив", null, "56784")).Places).Code);
        var controller = new AdminDeliverySettingsController(null!, Directory);
        Assert.IsType<JsonResult>(await controller.Settlements("Пловдив", "Родопи", null));
    }

    [Fact]
    public async Task OfficesMustMatchTheSelectedPlaceWithoutGuessing()
    {
        var village = (await Directory.LookupAsync("02693"))!;
        var town = (await Directory.LookupAsync("02720"))!;
        var plovdiv = (await Directory.LookupAsync("56784"))!;
        Assert.False(village.MatchesOffice("Баня"));
        Assert.False(village.MatchesOffice("Баня", region: "Пловдив"));
        Assert.True(village.MatchesOffice("БАНЯ", municipality: "Разлог"));
        Assert.True(town.MatchesOffice("гр. Баня"));
        Assert.False(town.MatchesOffice("с. Баня"));
        Assert.True(plovdiv.MatchesOffice("Plovdiv"));
        Assert.False(plovdiv.MatchesOffice("Пловдивци"));
        var bata = (await Directory.SearchAsync("Bata")).First();
        Assert.False((await Directory.LookupAsync(bata.Code))!.MatchesOffice("Bata"));
    }

    [Fact]
    public void ChangingOnlyTheCodeChangesDeliveryAndVisitWhilePreservingPlainCityName()
    {
        var quote = new DeliveryQuote(10, 0, DateTimeOffset.UtcNow);
        string Snapshot(string code) => OrderSplitService.DestinationSnapshot(new SplitDestination
        {
            Method = DeliveryMethod.OwnTransport, City = "Баня", SettlementCode = code, Address = "ул. Нова 1"
        }, quote);
        var original = Snapshot("02693");
        var first = OrderSplitService.ReadDestination(original);
        Assert.Equal("02693", first.SettlementCode);
        Assert.Equal("Баня", first.City);
        var next = Snapshot("02720");
        Assert.True(OrderEditingService.DestinationChanged(first, OrderSplitService.ReadDestination(next)));
        Assert.True(VisitRules.DeliveryDestinationChanged(original, next));
        Assert.False(VisitRules.DeliveryDestinationChanged(original, Snapshot("02693")));
    }
}
