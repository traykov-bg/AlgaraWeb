using System.Text.Json;
using Algara.Web.Services.Shipping;
using Algara.Web.ViewModels;

namespace Algara.UnitTests.Services;

public sealed class ProfileOrderDeliveryTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("{")]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("""{"Method":99}""")]
    [InlineData("""{"Method":3,"Address":true}""")]
    public void MissingOrInvalidSnapshotsDoNotImplyPickup(string? snapshot) =>
        Assert.Null(ProfileOrderDelivery.Read(snapshot));

    [Fact]
    public void ReadsSavedOfficeAndDoesNotIncludeInternalData()
    {
        var snapshot = JsonSerializer.Serialize(new
        {
            Method = DeliveryMethod.EcontOffice, City = "София", Office = new { Name = "Център", Address = "ул. Липа 1", Code = "Internal" },
            IsTest = true, PrivateNote = "Internal"
        });
        var destination = Assert.IsType<ProfileOrderDelivery>(ProfileOrderDelivery.Read(snapshot));
        Assert.Equal(DeliveryMethod.EcontOffice, destination.Method);
        Assert.True(destination.IsTest);
        Assert.Equal("София", destination.City);
        Assert.Equal(new ProfileDeliveryOffice("Център", "ул. Липа 1"), destination.Office);
        Assert.DoesNotContain("Internal", JsonSerializer.Serialize(destination));
    }

    [Fact]
    public void MinimalStorePickupIsValid() =>
        Assert.Equal(DeliveryMethod.Pickup, ProfileOrderDelivery.Read("""{"Method":0}""")?.Method);
}
