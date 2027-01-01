using Algara.Identity.Models;
using Algara.Identity.Services;
using Algara.Identity.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace Algara.UnitTests.Identity;

public sealed class UserServiceRegistrationTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Registration_ExistingEmail_ReturnsExistingDuplicateOutcomeWithoutSaving(bool customer)
    {
        using var context = new IdentityServiceTestContext(
            [new ApplicationUser { N = 7, UserName = "another-name", Email = "customer@example.test" }]);
        var service = new UserService(context, NullLogger<UserService>.Instance);

        if (customer)
            Assert.Null(await service.RegisterUserAsync(Data()));
        else
            Assert.False(await service.RegisterUserAsync("new-name", "customer@example.test", "abcdef"));

        Assert.Equal(0, context.SaveCount);
        Assert.DoesNotContain(context.ChangeTracker.Entries(), entry => entry.State == EntityState.Added);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Registration_UnrelatedSaveFailure_IsNotReportedAsDuplicateEmail(bool customer)
    {
        using var context = new IdentityServiceTestContext();
        var failure = new DbUpdateException("Unrelated persistence failure", new InvalidOperationException("Storage unavailable"));
        context.OnSave = () => throw failure;
        var service = new UserService(context, NullLogger<UserService>.Instance);

        var error = await Assert.ThrowsAsync<DbUpdateException>(async () =>
        {
            if (customer)
                await service.RegisterUserAsync(Data());
            else
                await service.RegisterUserAsync("new-name", "customer@example.test", "abcdef");
        });

        Assert.Same(failure, error);
        Assert.Equal(1, context.SaveCount);
        Assert.Equal(EntityState.Added, Assert.Single(context.ChangeTracker.Entries<ApplicationUser>()).State);
    }

    [Fact]
    public void IdentityModel_EnforcesBoundedUniqueEmail()
    {
        using var context = new IdentityServiceTestContext();
        var entity = context.Model.FindEntityType(typeof(ApplicationUser))!;
        var email = entity.FindProperty(nameof(ApplicationUser.Email))!;

        Assert.Equal(256, email.GetMaxLength());
        var index = Assert.Single(entity.GetIndexes(), index => index.Properties.SequenceEqual([email]));
        Assert.True(index.IsUnique);
        Assert.Equal("IX_Users_Email", index.GetDatabaseName());
    }

    [Fact]
    public async Task Registration_SavesAccountAndThreeRealChoicesTogether()
    {
        using var context = new IdentityServiceTestContext();
        // Observe the insert before the mock accepts changes without generating SQL identity values.
        List<UserConsent> entries = [];
        context.OnSave = () =>
        {
            var account = Assert.Single(context.ChangeTracker.Entries<ApplicationUser>());
            Assert.Equal(EntityState.Added, account.State);
            var rows = context.ChangeTracker.Entries<UserConsent>().ToList();
            Assert.All(rows, row =>
            {
                Assert.Equal(EntityState.Added, row.State);
                Assert.Equal(account.Property(u => u.N).CurrentValue, row.Property(c => c.UserN).CurrentValue);
            });
            entries = rows.Select(e => e.Entity).ToList();
        };
        var user = await new UserService(context, NullLogger<UserService>.Instance).RegisterUserAsync(Data());
        Assert.NotNull(user);
        Assert.Equal(1, context.SaveCount);
        Assert.Equal(3, entries.Count);
        Assert.All(entries, c => Assert.Same(user, c.User));
        Assert.DoesNotContain(entries, c => c.ConsentType == ConsentTypes.Age18);
    }

    [Fact]
    public async Task Registration_RejectsPreviousTariffBeforeSaving()
    {
        using var context = new IdentityServiceTestContext();
        context.Tariffs.Add(new() { Id = 17 });
        Assert.Null(await new UserService(context, NullLogger<UserService>.Instance).RegisterUserAsync(Data()));
        Assert.Equal(0, context.SaveCount);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Registration_RecordsTariffEditionOnlyOnTerms(bool marketingOffered)
    {
        var data = new RegistrationData { TermsAccepted = true, ReturnTariffId = 7 };
        var consents = data.Consents(12, DateTime.UnixEpoch, marketingOffered);
        Assert.Equal(PolicyVersions.TermsFor(7), Assert.Single(consents, c => c.ConsentType == ConsentTypes.Terms).PolicyVersion);
        Assert.Equal(PolicyVersions.Privacy, Assert.Single(consents, c => c.ConsentType == ConsentTypes.Privacy).PolicyVersion);
        Assert.Equal(marketingOffered ? 3 : 2, consents.Count);
    }

    [Fact]
    public async Task Registration_WithoutAcceptance_DoesNotSaveAUserOrConsent()
    {
        using var context = new IdentityServiceTestContext();
        var data = Data();
        data.TermsAccepted = false;
        Assert.Null(await new UserService(context, NullLogger<UserService>.Instance).RegisterUserAsync(data));
        Assert.Equal(0, context.SaveCount);
    }

    private static RegistrationData Data() => new()
    {
        TermsAccepted = true,
        Email = "customer@example.test",
        Password = "abcdef",
        FirstName = "Ива",
        LastName = "Иванова"
    };
}
