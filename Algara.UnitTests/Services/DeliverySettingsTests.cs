using System.Linq.Expressions;
using System.Reflection;
using System.Security.Claims;
using System.Text.Json;
using Algara.Identity.Authorization;
using Algara.Identity.Data;
using Algara.Identity.Models;
using Algara.UnitTests.Controllers;
using Algara.Web.Authorization;
using Algara.Web.Controllers;
using Algara.Web.Services.Shipping;
using Algara.Web.Services.Shipping.Carriers;
using Algara.Web.ViewModels.Admin;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Query;
using Moq;
using Place = Algara.Web.Services.Shipping.Settlement;

namespace Algara.UnitTests.Services;

public sealed class DeliverySettingsTests
{
    [Fact]
    public async Task MissingSettingsDoNotInventFreeDestinationsOrEnableAutomaticPricing()
    {
        using var db = new SettingsReadContext(new CourierConfiguration { Id = 1 });
        var settings = new DeliverySettingsService(db, Protector(), DirectoryMock().Object);
        var form = await settings.GetFormAsync();
        Assert.Null(DeliverySettingsService.Validate(form));
        Assert.False(form.Econt.Enabled);
        Assert.False(form.Speedy.Enabled);
        Assert.True(form.Transport.Enabled);
        Assert.Null(form.Transport.ReturnInsideFee);
        Assert.Null(form.Transport.ReturnOutsideFee);
        Assert.Equal("none", form.Transport.ExpectedVersion);
        Assert.Empty(form.Transport.FreeSettlementCodes!);
        Assert.Empty(form.FreeSettlements!);
        Assert.Contains("Пловдив", form.Regions);
        var quote = await settings.GetTransportAsync();
        Assert.Equal(new TransportQuoteSettings(true, 100m, 100m, true, true, ""), quote);
        Assert.False(quote.IsConfigured);
        Assert.False(quote.IsFree("56784"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("None")]
    [InlineData("AAAAAAAAAAB=")]
    [InlineData(" AAAAAAAAAAA=")]
    [InlineData("AQIDBA==")]
    public async Task InvalidVersionRejectsBeforeDatabaseAndDiscardsAllSubmittedSecrets(string? version)
    {
        using var db = new IdentityDbContext(new DbContextOptions<IdentityDbContext>());
        var form = SecretForm();
        form.Econt.ExpectedVersion = version!;
        var error = await new DeliverySettingsService(db, Protector(), DirectoryMock().Object).SaveAsync(new ClaimsPrincipal(), form);
        Assert.NotEmpty(error!);
        Assert.DoesNotContain("synthetic", error!, StringComparison.Ordinal);
        Assert.Null(form.Econt.Password);
        Assert.Null(form.Speedy.Password);
    }

    [Theory]
    [InlineData("Econt")]
    [InlineData("Speedy")]
    [InlineData("Transport")]
    public async Task MissingSectionCannotThrowOrRetainOtherSecrets(string section)
    {
        using var db = new IdentityDbContext(new DbContextOptions<IdentityDbContext>());
        var form = SecretForm();
        typeof(DeliverySettingsForm).GetProperty(section)!.SetValue(form, null);
        var error = await new DeliverySettingsService(db, Protector(), DirectoryMock().Object).SaveAsync(new ClaimsPrincipal(), form);
        Assert.NotEmpty(error!);
        Assert.Null(form.Econt?.Password);
        Assert.Null(form.Speedy?.Password);
    }

    [Theory]
    [InlineData("Пловдив")]
    [InlineData("99999")]
    [InlineData("56784,")]
    [InlineData("56784,56784")]
    [InlineData("56784, 68134")]
    [InlineData("56784,99999")]
    [InlineData("5678")]
    [InlineData("５６７８４")]
    public async Task OnlyDistinctKnownCodesCanEnableAutomaticPricing(string codes)
    {
        using var db = new SettingsReadContext(new CourierConfiguration { Id = 1 }, new() { FreeSettlementCodes = codes });
        var settings = new DeliverySettingsService(db, Protector(), DirectoryMock().Object);
        var form = await settings.GetFormAsync();
        var error = await settings.SaveAsync(new ClaimsPrincipal(), form);
        Assert.Contains("картотеката", error);
        Assert.False((await settings.GetTransportAsync()).IsConfigured);
    }

    [Fact]
    public async Task StoredPricesAndSettlementIdentitiesReachFormAndQuoteWithoutLosingSwitchesOrVersion()
    {
        var row = new TransportConfiguration
        {
            Enabled = false, OutsideFee = 0, FreeCourierThreshold = 85.49m, FreeCourierEnabled = false,
            ReturnInsideFee = 12.35m, ReturnOutsideFee = 49.90m,
            OfferTransportFallback = false, FreeSettlementCodes = "07079,56784,68134", RowVersion = [1,2,3,4,5,6,7,8]
        };
        using var db = new SettingsReadContext(new CourierConfiguration { Id = 1 }, row);
        var settings = new DeliverySettingsService(db, Protector(), DirectoryMock().Object);
        var form = await settings.GetFormAsync();
        Assert.Null(DeliverySettingsService.Validate(form));
        Assert.Equal(Convert.ToBase64String(row.RowVersion), form.Transport.ExpectedVersion);
        Assert.Equal(row.FreeSettlementCodes, form.Transport.FreeSettlementCodes);
        Assert.Equal("Бургас", form.FreeSettlements!["07079"].Name);
        Assert.Equal(3, form.FreeSettlements.Count);
        Assert.Equal(row.FreeCourierThreshold, form.Transport.FreeCourierThreshold);
        Assert.Equal(row.ReturnInsideFee, form.Transport.ReturnInsideFee);
        Assert.Equal(row.ReturnOutsideFee, form.Transport.ReturnOutsideFee);
        Assert.False(form.Transport.FreeCourierEnabled);
        Assert.False(form.Transport.Enabled);
        Assert.False(form.Transport.OfferTransportFallback);
        var quote = await settings.GetTransportAsync();
        Assert.Equal(new TransportQuoteSettings(false, 0, 85.49m, false, false, row.FreeSettlementCodes), quote);
        Assert.True(quote.IsConfigured);
        Assert.True(quote.IsFree("07079"));
        Assert.False(quote.IsFree("7079"));
        Assert.True(quote.IsFree("56784"));
        Assert.True(quote.IsFree("68134"));
        Assert.False(quote.IsFree("5678"));
        Assert.False(quote.IsFree("56784,68134"));
        Assert.False(quote.IsFree("Пловдив"));
        Assert.False(quote.IsFree(""));
    }

    [Theory]
    [InlineData("Transport.FreeSettlementCodes", "56784", "Пловдив")]
    [InlineData("Transport.OutsideFee", "07079", "Бургас")]
    public async Task InvalidPostReloadsRegionsAndUsesSavedCodesOnlyForARejectedHiddenField(string errorField,
        string expectedCode, string expectedName)
    {
        using var db = new SettingsReadContext(new CourierConfiguration { Id = 1 }, new() { FreeSettlementCodes = "56784" });
        var directory = DirectoryMock();
        var controller = SettingsController(db, directory.Object);
        var form = SecretForm();
        form.Transport.FreeSettlementCodes = "07079";
        controller.ModelState.AddModelError(errorField, "Rejected");
        var view = Assert.IsType<ViewResult>(await controller.Index(form));
        var displayed = Assert.IsType<DeliverySettingsForm>(view.Model);
        Assert.Contains("Пловдив", displayed.Regions);
        Assert.Equal(expectedCode, displayed.Transport.FreeSettlementCodes);
        Assert.Equal(expectedName, Assert.Single(displayed.FreeSettlements!).Value.Name);
        Assert.Null(displayed.Econt.Password);
        Assert.Null(displayed.Speedy.Password);
        directory.Verify(d => d.FindManyAsync(It.IsAny<IEnumerable<string>>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task SaveUsesOneFreshDirectoryReadAndKeepsMissingCodesVisibleOnError()
    {
        using var db = new SettingsReadContext(new CourierConfiguration { Id = 1 }, new() { FreeSettlementCodes = "68134" });
        var directory = DirectoryMock();
        var controller = SettingsController(db, directory.Object);
        var form = SecretForm();
        form.Transport.FreeSettlementCodes = "07079,56784,99999";
        var view = Assert.IsType<ViewResult>(await controller.Index(form));
        var displayed = Assert.IsType<DeliverySettingsForm>(view.Model);
        Assert.False(controller.ModelState.IsValid);
        Assert.Contains("Бургас", displayed.Regions);
        Assert.Equal("07079,56784,99999", displayed.Transport.FreeSettlementCodes);
        Assert.Equal("Пловдив", displayed.FreeSettlements!["56784"].Name);
        Assert.Equal("Бургас", displayed.FreeSettlements["07079"].Name);
        Assert.False(displayed.FreeSettlements.ContainsKey("99999"));
        Assert.Null(displayed.Econt.Password);
        Assert.Null(displayed.Speedy.Password);
        directory.Verify(d => d.FindManyAsync(It.IsAny<IEnumerable<string>>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Theory]
    [InlineData("12345,12345")]
    [InlineData("５６７８４")]
    [InlineData("1234")]
    [InlineData("56784,")]
    public async Task MalformedCodesAreRejectedBeforeQueryingTheDirectory(string codes)
    {
        using var db = new IdentityDbContext(new DbContextOptions<IdentityDbContext>());
        var directory = new Mock<ISettlementDirectory>(MockBehavior.Strict);
        var form = SecretForm();
        form.Transport.FreeSettlementCodes = codes;
        var error = await new DeliverySettingsService(db, Protector(), directory.Object).SaveAsync(new ClaimsPrincipal(), form);
        Assert.Contains("картотеката", error);
        Assert.Null(form.Econt.Password);
        directory.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData("-0.01")]
    [InlineData("1.234")]
    [InlineData("10000000000")]
    public void AmountsCannotBeNegativeRoundedOrOverflowSql(string text)
    {
        var amount = decimal.Parse(text, System.Globalization.CultureInfo.InvariantCulture);
        var form = new DeliverySettingsForm();
        form.Transport.OutsideFee = amount;
        Assert.NotNull(DeliverySettingsService.Validate(form));
        form.Transport.OutsideFee = 0;
        form.Transport.FreeCourierThreshold = amount;
        Assert.NotNull(DeliverySettingsService.Validate(form));
        form.Transport.FreeCourierThreshold = 0;
        Assert.Null(DeliverySettingsService.Validate(form));
    }

    [Theory]
    [InlineData("-0.01")]
    [InlineData("10000000000")]
    [InlineData("1.234")]
    public void ReturnPricesCannotBeNegativeRoundedOrOverflowThePriceField(string text)
    {
        var amount = decimal.Parse(text, System.Globalization.CultureInfo.InvariantCulture);
        var form = new DeliverySettingsForm();
        form.Transport.FreeSettlementCodes = "56784";
        form.Transport.ReturnInsideFee = amount;
        form.Transport.ReturnOutsideFee = 0m;
        Assert.NotNull(DeliverySettingsService.Validate(form));
        form.Transport.ReturnInsideFee = 0m;
        form.Transport.ReturnOutsideFee = amount;
        Assert.NotNull(DeliverySettingsService.Validate(form));
    }

    [Fact]
    public void ReturnPricingIsOptionalButNeedsBothZonesAndASelection()
    {
        var form = new DeliverySettingsForm();
        Assert.Null(DeliverySettingsService.Validate(form));
        form.Transport.ReturnInsideFee = 0m;
        Assert.NotNull(DeliverySettingsService.Validate(form));
        form.Transport.ReturnOutsideFee = 0m;
        Assert.NotNull(DeliverySettingsService.Validate(form));
        form.Transport.FreeSettlementCodes = "56784";
        Assert.Null(DeliverySettingsService.Validate(form));
        form.Transport.ReturnOutsideFee = 9999999999.99m;
        Assert.Null(DeliverySettingsService.Validate(form));
        form.Transport.ReturnInsideFee = null;
        Assert.NotNull(DeliverySettingsService.Validate(form));
    }

    [Fact]
    public async Task OnlyReturnPriceAndActiveZoneChangesCreateNewEditions()
    {
        var places = await DirectoryMock().Object.FindManyAsync(["56784", "68134"]);
        var saved = new TransportConfiguration();
        var next = new TransportSettingsForm();
        Assert.Null(DeliverySettingsService.RevisedReturnTariff(saved, next, "56784", [places["56784"]]));
        next.ReturnInsideFee = 0m;
        next.ReturnOutsideFee = 50.25m;
        var first = Assert.IsType<ReturnTransportTariff>(
            DeliverySettingsService.RevisedReturnTariff(saved, next, "56784", [places["56784"]]));
        Assert.Equal(0m, first.InsideFee);
        Assert.Equal(50.25m, first.OutsideFee);
        Assert.Equal("56784", first.FreeSettlementCodes);
        Assert.Contains("Пловдив", first.ZoneDescription);
        saved.ReturnInsideFee = next.ReturnInsideFee;
        saved.ReturnOutsideFee = next.ReturnOutsideFee;
        saved.FreeSettlementCodes = first.FreeSettlementCodes;
        next.OutsideFee = 120m;
        Assert.Null(DeliverySettingsService.RevisedReturnTariff(saved, next, "56784", [places["56784"]]));
        var expanded = Assert.IsType<ReturnTransportTariff>(
            DeliverySettingsService.RevisedReturnTariff(saved, next, "56784,68134", places.Values));
        Assert.Contains("София", expanded.ZoneDescription);
        Assert.DoesNotContain("София", first.ZoneDescription);
        next.ReturnInsideFee = 15m;
        var changed = Assert.IsType<ReturnTransportTariff>(
            DeliverySettingsService.RevisedReturnTariff(saved, next, "56784", [places["56784"]]));
        Assert.Equal(15m, changed.InsideFee);
        next.ReturnInsideFee = next.ReturnOutsideFee = null;
        var cleared = Assert.IsType<ReturnTransportTariff>(
            DeliverySettingsService.RevisedReturnTariff(saved, next, "56784", [places["56784"]]));
        Assert.Null(cleared.InsideFee);
        Assert.Null(cleared.OutsideFee);
        Assert.Empty(cleared.FreeSettlementCodes);
        Assert.Empty(cleared.ZoneDescription);
    }

    [Fact]
    public void RemovingAndReplacingASecretTogetherIsRejected()
    {
        var form = new DeliverySettingsForm();
        form.Econt.Password = "synthetic-password";
        form.Econt.RemovePassword = true;
        Assert.NotNull(DeliverySettingsService.Validate(form));
        form.Econt.Password = null;
        Assert.Null(DeliverySettingsService.Validate(form));
    }

    [Fact]
    public void CredentialLengthsMatchGatewayLimits()
    {
        var form = new DeliverySettingsForm();
        form.Econt.UserName = new string('u', 200);
        form.Econt.Password = new string('p', 1000);
        Assert.Null(DeliverySettingsService.Validate(form));
        form.Econt.UserName += "u";
        Assert.NotNull(DeliverySettingsService.Validate(form));
        form.Econt.UserName = "user";
        form.Econt.Password += "p";
        Assert.NotNull(DeliverySettingsService.Validate(form));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void EnvironmentChangeRequiresPasswordReentryOrRemovalEvenWhenDisabled(bool previousSandbox, bool enabled)
    {
        var saved = new CourierConfiguration { UseSandbox = previousSandbox, UserName = "account", ProtectedPassword = "stored-ciphertext" };
        var entry = new CourierSettingsForm { UseSandbox = !previousSandbox, Enabled = enabled, UserName = "account" };
        Assert.NotNull(DeliverySettingsService.ValidateCredentialTransition(saved, entry));
        entry.Password = "newly-entered-secret";
        Assert.Null(DeliverySettingsService.ValidateCredentialTransition(saved, entry));
        entry.Password = null;
        entry.RemovePassword = true;
        Assert.Null(DeliverySettingsService.ValidateCredentialTransition(saved, entry));
    }

    [Fact]
    public void UnchangedProfileRetainsPasswordButAnotherUserCannotInheritIt()
    {
        var saved = new CourierConfiguration { UserName = "account", UseSandbox = true, ProtectedPassword = "stored-ciphertext" };
        var entry = new CourierSettingsForm { UserName = " account ", UseSandbox = true };
        Assert.Null(DeliverySettingsService.ValidateCredentialTransition(saved, entry));
        entry.UserName = "another-account";
        Assert.NotNull(DeliverySettingsService.ValidateCredentialTransition(saved, entry));
        saved.ProtectedPassword = null;
        Assert.Null(DeliverySettingsService.ValidateCredentialTransition(saved, entry));
        Assert.Null(DeliverySettingsService.ValidateCredentialTransition(null, entry));
    }

    [Fact]
    public async Task SpeedySandboxIsRejectedBeforeDatabaseAndSecretsAreDiscarded()
    {
        using var db = new IdentityDbContext(new DbContextOptions<IdentityDbContext>());
        var form = SecretForm();
        form.Speedy.UseSandbox = true;
        var error = await new DeliverySettingsService(db, Protector(), DirectoryMock().Object).SaveAsync(new ClaimsPrincipal(), form);
        Assert.Contains("Speedy", error);
        Assert.Null(form.Econt.Password);
        Assert.Null(form.Speedy.Password);
    }

    [Theory]
    [InlineData(true, false, false)]
    [InlineData(true, true, true)]
    [InlineData(false, false, true)]
    public void PublicDemoUsernameRequiresEcontSandboxWhenEnabled(bool enabled, bool sandbox, bool accepted)
    {
        var form = new DeliverySettingsForm();
        form.Econt.UserName = " IASP-DEV ";
        form.Econt.Enabled = enabled;
        form.Econt.UseSandbox = sandbox;
        var error = DeliverySettingsService.Validate(form);
        Assert.Equal(accepted, error == null);
        if (!accepted) Assert.Contains("iasp-dev", error);
    }

    [Theory]
    [InlineData("demo.econt.com/ee/services/")]
    [InlineData("https://ee.econt.com/services/")]
    [InlineData("demo.econt.com\\ee\\services")]
    public async Task ApiAddressCannotBeSavedAsUsername(string username)
    {
        using var db = new IdentityDbContext(new DbContextOptions<IdentityDbContext>());
        var form = SecretForm();
        form.Econt.UserName = username;
        var error = await new DeliverySettingsService(db, Protector(), DirectoryMock().Object).SaveAsync(new ClaimsPrincipal(), form);
        Assert.Contains("API", error);
        Assert.DoesNotContain(username, error);
        Assert.Null(form.Econt.Password);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PersistedEnvironmentReachesAdminFormAndCarrierConnectionWithoutRevealingPassword(bool sandbox)
    {
        var protector = Protector();
        var saved = ConfiguredCourier(protector, sandbox);
        using var db = new SettingsReadContext(saved);
        var service = new DeliverySettingsService(db, protector, DirectoryMock().Object);
        var form = await service.GetFormAsync();
        Assert.Equal(sandbox, form.Econt.UseSandbox);
        Assert.True(form.Econt.HasReadablePassword);
        Assert.Null(form.Econt.Password);
        var connection = await service.GetCourierAsync(CourierProvider.Econt);
        Assert.NotNull(connection);
        Assert.Equal(sandbox, connection.UseSandbox);
        Assert.Equal("synthetic-password", connection.Password);
    }

    [Theory]
    [InlineData(1, false, "iasp-dev")]
    [InlineData(1, false, "demo.econt.com/ee/services/")]
    [InlineData(2, true, "account")]
    public async Task LegacyUnsafeConfigurationCannotProduceCarrierConnection(int provider, bool sandbox, string username)
    {
        var protector = Protector();
        var saved = ConfiguredCourier(protector, sandbox);
        saved.Id = provider;
        saved.UserName = username;
        using var db = new SettingsReadContext(saved);
        Assert.Null(await new DeliverySettingsService(db, protector, DirectoryMock().Object).GetCourierAsync((CourierProvider)provider));
    }

    [Fact]
    public void SettingsAuditRecordsEnvironmentWithoutUsernameOrSecrets()
    {
        var saved = ConfiguredCourier(Protector(), true);
        var audit = (string)typeof(DeliverySettingsService).GetMethod("Audit", BindingFlags.NonPublic | BindingFlags.Static)!
            .Invoke(null, [new[] { saved }, new TransportConfiguration { FreeSettlementCodes = "56784", OutsideFee = 123.45m, ReturnInsideFee = 0m, ReturnOutsideFee = 65.78m }])!;
        using var parsed = JsonDocument.Parse(audit);
        Assert.True(parsed.RootElement.GetProperty("Couriers")[0].GetProperty("UseSandbox").GetBoolean());
        var transport = parsed.RootElement.GetProperty("Transport");
        Assert.Equal("56784", transport.GetProperty("FreeSettlementCodes").GetString());
        Assert.Equal(123.45m, transport.GetProperty("OutsideFee").GetDecimal());
        Assert.Equal(0m, transport.GetProperty("ReturnInsideFee").GetDecimal());
        Assert.Equal(65.78m, transport.GetProperty("ReturnOutsideFee").GetDecimal());
        Assert.DoesNotContain(saved.UserName, audit);
        Assert.DoesNotContain(saved.ProtectedPassword!, audit);
        Assert.DoesNotContain("synthetic-password", audit);
    }

    [Fact]
    public void SecretRoundTripsWithoutPlaintextStorageOrDiagnosticExposure()
    {
        var protector = Protector();
        const string password = "synthetic-secret-only";
        var encrypted = protector.Protect(password);
        Assert.NotEqual(password, encrypted);
        Assert.DoesNotContain(password, encrypted);
        Assert.True(protector.TryUnprotect(encrypted, out var plain));
        Assert.Equal(password, plain);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not-encrypted")]
    public void InvalidCiphertextReturnsNoPlaintext(string? encrypted)
    {
        Assert.False(Protector().TryUnprotect(encrypted, out var plain));
        Assert.Empty(plain);
    }

    [Theory]
    [InlineData(" ")]
    [InlineData("\t")]
    [InlineData("password\0")]
    public void ProtectedButUnusableSecretsAreNotReadable(string value)
    {
        var protector = Protector();
        Assert.False(protector.TryUnprotect(protector.Protect(value), out var plain));
        Assert.Empty(plain);
    }

    [Fact]
    public void WrongKeyRingAndOtherPurposeCannotDecryptDeliverySecrets()
    {
        var provider = new EphemeralDataProtectionProvider();
        var protector = new DeliverySecretProtector(provider);
        Assert.False(Protector().TryUnprotect(protector.Protect("synthetic-secret"), out var wrongRing));
        Assert.Empty(wrongRing);
        var ciphertext = provider.CreateProtector("Algara.UnrelatedPurpose").Protect("synthetic-secret");
        Assert.False(protector.TryUnprotect(ciphertext, out var wrongPurpose));
        Assert.Empty(wrongPurpose);
    }

    [Fact]
    public void EndpointRequiresAdminPermissionPostAntiforgeryAndNoStore()
    {
        var controller = typeof(AdminDeliverySettingsController);
        Assert.Contains(PermissionCatalog.Settings.Manage, controller.GetCustomAttributes<RequirePermissionAttribute>().SelectMany(x => x.Permissions));
        Assert.True(PermissionCatalog.Find(PermissionCatalog.Settings.Manage)!.AdminOnly);
        Assert.True(controller.GetCustomAttribute<ResponseCacheAttribute>()!.NoStore);
        var action = controller.GetMethod(nameof(AdminDeliverySettingsController.Index), [typeof(DeliverySettingsForm)])!;
        Assert.NotNull(action.GetCustomAttribute<HttpPostAttribute>());
        Assert.NotNull(action.GetCustomAttribute<ValidateAntiForgeryTokenAttribute>());
    }

    [Theory]
    [InlineData(StaffRoles.Moderator)]
    [InlineData(StaffRoles.CatalogEditor)]
    [InlineData(StaffRoles.OrderManager)]
    public async Task ForgedGrantAndAdminCookieRoleCannotBypassLiveAdminRequirement(string role)
    {
        using var db = new StaffAccessTestContext(role, [PermissionCatalog.Settings.Manage]);
        var actor = StaffAccessTestContext.Principal();
        ((ClaimsIdentity)actor.Identity!).AddClaim(new Claim(ClaimTypes.Role, StaffRoles.Admin));
        Assert.False(await new StaffAccessService(db).HasPermissionAsync(actor, PermissionCatalog.Settings.Manage));
    }

    [Fact]
    public void SqlMappingUsesRowVersionsSingletonAndExactMoneyPrecision()
    {
        using var db = new IdentityDbContext(new DbContextOptionsBuilder<IdentityDbContext>()
            .UseSqlServer("Server=(local);Database=NeverOpenedDeliveryUnitTest;Integrated Security=True;TrustServerCertificate=True").Options);
        var model = db.GetService<IDesignTimeModel>().Model;
        var courier = model.FindEntityType(typeof(CourierConfiguration))!;
        var transport = model.FindEntityType(typeof(TransportConfiguration))!;
        Assert.True(courier.FindProperty(nameof(CourierConfiguration.RowVersion))!.IsConcurrencyToken);
        Assert.True(transport.FindProperty(nameof(TransportConfiguration.RowVersion))!.IsConcurrencyToken);
        Assert.Equal(ValueGenerated.OnAddOrUpdate, courier.FindProperty(nameof(CourierConfiguration.RowVersion))!.ValueGenerated);
        foreach (var name in new[] { nameof(TransportConfiguration.OutsideFee), nameof(TransportConfiguration.FreeCourierThreshold) })
        {
            var amount = transport.FindProperty(name)!;
            Assert.Equal(12, amount.GetPrecision());
            Assert.Equal(2, amount.GetScale());
            Assert.Equal(100m, amount.GetDefaultValue());
            Assert.Equal(ValueGenerated.Never, amount.ValueGenerated);
        }
        Assert.Contains(courier.GetCheckConstraints(), check => check.Name == "CK_CourierConfigurations_Provider");
        Assert.Contains(courier.GetCheckConstraints(), check => check.Name == "CK_CourierConfigurations_Sandbox");
        Assert.Equal(false, courier.FindProperty(nameof(CourierConfiguration.UseSandbox))!.GetDefaultValue());
        Assert.Contains(transport.GetCheckConstraints(), check => check.Name == "CK_TransportConfigurations_Singleton");
        Assert.Contains(transport.GetCheckConstraints(), check => check.Name == "CK_TransportConfigurations_Amounts");
        var tariff = model.FindEntityType(typeof(ReturnTransportTariff))!;
        Assert.Contains(transport.GetCheckConstraints(), check => check.Name == "CK_TransportConfigurations_ReturnFees");
        Assert.Contains(tariff.GetCheckConstraints(), check => check.Name == "CK_ReturnTransportTariffs_Fees");
        foreach (var amount in new[]
        {
            transport.FindProperty(nameof(TransportConfiguration.ReturnInsideFee))!,
            transport.FindProperty(nameof(TransportConfiguration.ReturnOutsideFee))!,
            tariff.FindProperty(nameof(ReturnTransportTariff.InsideFee))!,
            tariff.FindProperty(nameof(ReturnTransportTariff.OutsideFee))!
        })
        {
            Assert.True(amount.IsNullable);
            Assert.Equal(18, amount.GetPrecision());
            Assert.Equal(2, amount.GetScale());
            Assert.Null(amount.GetDefaultValue());
        }
        Assert.Equal("", transport.FindProperty(nameof(TransportConfiguration.FreeSettlementCodes))!.GetDefaultValue());
    }

    private static AdminDeliverySettingsController SettingsController(IdentityDbContext db, ISettlementDirectory directory)
    {
        var http = new DefaultHttpContext();
        return new AdminDeliverySettingsController(new DeliverySettingsService(db, Protector(), directory), directory)
        {
            ControllerContext = new ControllerContext { HttpContext = http },
            TempData = new TempDataDictionary(http, Mock.Of<ITempDataProvider>())
        };
    }

    private static Mock<ISettlementDirectory> DirectoryMock()
    {
        Place[] places =
        [
            new("07079", "гр.", "Бургас", "Бургас", "Бургас", "Burgas"),
            new("56784", "гр.", "Пловдив", "Пловдив", "Пловдив", "Plovdiv"),
            new("68134", "гр.", "София", "Столична", "София", "Sofia")
        ];
        var directory = new Mock<ISettlementDirectory>(MockBehavior.Strict);
        directory.Setup(d => d.RegionsAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(places.Select(p => p.Region).ToArray());
        directory.Setup(d => d.FindManyAsync(It.IsAny<IEnumerable<string>>(), It.IsAny<CancellationToken>()))
            .Returns((IEnumerable<string> codes, CancellationToken _) => Task.FromResult<IReadOnlyDictionary<string, Place>>(
                places.Where(p => codes.Contains(p.Code)).ToDictionary(p => p.Code)));
        return directory;
    }

    private static DeliverySecretProtector Protector() => new(new EphemeralDataProtectionProvider());
    private static CourierConfiguration ConfiguredCourier(DeliverySecretProtector protector, bool sandbox) => new()
    {
        Id = 1, Enabled = true, UseSandbox = sandbox, UserName = "synthetic-account",
        ProtectedPassword = protector.Protect("synthetic-password"), SenderClientNumber = "123456",
        SenderOfficeCode = "1000", SenderName = "Synthetic sender", SenderPhone = "0888000000"
    };

    private sealed class SettingsReadContext : IdentityDbContext
    {
        public SettingsReadContext(CourierConfiguration row, TransportConfiguration? transport = null) : base(new DbContextOptions<IdentityDbContext>())
        {
            CourierConfigurations = ReadSet(new[] { row });
            TransportConfigurations = ReadSet<TransportConfiguration>(transport == null ? [] : [transport]);
            AccessAuditEvents = ReadSet(Array.Empty<AccessAuditEvent>());
        }

        private static DbSet<T> ReadSet<T>(IEnumerable<T> rows) where T : class
        {
            var query = new AsyncRows<T>(rows);
            var set = new Mock<DbSet<T>>();
            set.As<IQueryable<T>>().SetupGet(s => s.Provider).Returns(((IQueryable<T>)query).Provider);
            set.As<IQueryable<T>>().SetupGet(s => s.Expression).Returns(((IQueryable<T>)query).Expression);
            set.As<IQueryable<T>>().SetupGet(s => s.ElementType).Returns(typeof(T));
            set.As<IQueryable<T>>().Setup(s => s.GetEnumerator()).Returns(() => ((IEnumerable<T>)query).GetEnumerator());
            set.As<IAsyncEnumerable<T>>().Setup(s => s.GetAsyncEnumerator(It.IsAny<CancellationToken>()))
                .Returns((CancellationToken token) => query.GetAsyncEnumerator(token));
            return set.Object;
        }
    }

    private sealed class AsyncRows<T> : EnumerableQuery<T>, IAsyncEnumerable<T>, IQueryable<T>
    {
        public AsyncRows(IEnumerable<T> rows) : base(rows) { }
        public AsyncRows(Expression expression) : base(expression) { }
        IQueryProvider IQueryable.Provider => new AsyncProvider(this);
        public IAsyncEnumerator<T> GetAsyncEnumerator(CancellationToken cancellationToken = default) =>
            new AsyncEnumerator<T>(this.AsEnumerable().GetEnumerator(), cancellationToken);
    }

    private sealed class AsyncEnumerator<T>(IEnumerator<T> inner, CancellationToken token) : IAsyncEnumerator<T>
    {
        public T Current => inner.Current;
        public ValueTask DisposeAsync() { inner.Dispose(); return ValueTask.CompletedTask; }
        public ValueTask<bool> MoveNextAsync() { token.ThrowIfCancellationRequested(); return ValueTask.FromResult(inner.MoveNext()); }
    }

    private sealed class AsyncProvider(IQueryProvider inner) : IAsyncQueryProvider
    {
        public IQueryable CreateQuery(Expression expression) => (IQueryable)Activator.CreateInstance(typeof(AsyncRows<>).MakeGenericType(expression.Type.GetGenericArguments().Single()), expression)!;
        public IQueryable<T> CreateQuery<T>(Expression expression) => new AsyncRows<T>(expression);
        public object? Execute(Expression expression) => inner.Execute(expression);
        public TResult Execute<TResult>(Expression expression) => inner.Execute<TResult>(expression);
        public TResult ExecuteAsync<TResult>(Expression expression, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var result = inner.Execute(expression);
            return (TResult)typeof(Task).GetMethod(nameof(Task.FromResult))!.MakeGenericMethod(typeof(TResult).GetGenericArguments().Single()).Invoke(null, [result])!;
        }
    }
    private static DeliverySettingsForm SecretForm() => new()
    {
        Econt = new() { Password = "synthetic-econt-password" },
        Speedy = new() { Password = "synthetic-speedy-password" }
    };
}
