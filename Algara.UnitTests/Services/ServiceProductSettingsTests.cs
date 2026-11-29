using Algara.Web.Services;
using Algara.Web.ViewModels.Admin;

namespace Algara.UnitTests.Services;

public class ServiceProductSettingsTests
{
    private static ServiceProductSettingsForm Form() => new()
    {
        DeliveryVersion = "AAAAAAAAAAE=", AssemblyVersion = "AAAAAAAAAAI=", AdditionalVersion = "AAAAAAAAAAM="
    };

    [Fact]
    public void UnassignedRegistersAreAllowedDuringSetup()
        => Assert.Empty(ServiceProductSettingsService.Validate(Form()));

    [Fact]
    public void DuplicateProductsAreReportedBesideEachAffectedRole()
    {
        var form = Form();
        form.DeliveryProductN = 17;
        form.AssemblyProductN = 17;
        form.AdditionalProductN = 18;
        var errors = ServiceProductSettingsService.Validate(form);
        Assert.Equal(2, errors.Count);
        Assert.Contains(errors, e => e.Field == nameof(form.DeliveryProductN) && e.MessageKey == "DuplicateService");
        Assert.Contains(errors, e => e.Field == nameof(form.AssemblyProductN) && e.MessageKey == "DuplicateService");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("AAAAAAAAAA==")]
    [InlineData("not-a-token!")]
    public void InvalidVersionRequiresReloadWithoutReplacingTheDraft(string? version)
    {
        var form = Form();
        form.AssemblyVersion = version;
        form.AssemblyProductN = 17;
        Assert.Contains(ServiceProductSettingsService.Validate(form), e => e.Field == nameof(form.AssemblyProductN) && e.MessageKey == "Stale");
        Assert.Equal(17, form.AssemblyProductN);
        Assert.Equal(version, form.AssemblyVersion);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void NonPositiveProductIdentifiersAreRejected(int id)
    {
        var form = Form(); form.AdditionalProductN = id;
        Assert.Contains(ServiceProductSettingsService.Validate(form), e => e.Field == nameof(form.AdditionalProductN) && e.MessageKey == "InvalidService");
    }
}
