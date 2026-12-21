using Algara.Data.Data;
using Algara.Data.Models;
using Algara.UnitTests.Controllers;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;

namespace Algara.UnitTests.Models;

public sealed class RetailPartnerRegistryTests
{
    [Fact]
    public void SchemaSeedsOneUnassignedRowWithRestrictedPartnerAndConcurrencyToken()
    {
        using var db = new ShopDbContext(new DbContextOptionsBuilder<ShopDbContext>().UseSqlServer().Options);
        var type = db.GetService<IDesignTimeModel>().Model.FindEntityType(typeof(RetailPartnerRegister))!;
        Assert.Equal(ValueGenerated.Never, Assert.Single(type.FindPrimaryKey()!.Properties).ValueGenerated);
        Assert.Equal("[N] = 1", Assert.Single(type.GetCheckConstraints()).Sql);
        Assert.Equal(1, Assert.Single(type.GetSeedData())[nameof(RetailPartnerRegister.N)]);
        var foreignKey = Assert.Single(type.GetForeignKeys());
        Assert.Equal(typeof(Partner), foreignKey.PrincipalEntityType.ClrType);
        Assert.False(foreignKey.IsRequired);
        Assert.Equal(DeleteBehavior.Restrict, foreignKey.DeleteBehavior);
        var version = type.FindProperty(nameof(RetailPartnerRegister.RowVersion))!;
        Assert.True(version.IsConcurrencyToken);
        Assert.Equal(ValueGenerated.OnAddOrUpdate, version.ValueGenerated);
    }

    [Fact]
    public async Task EmptyRegisterUsesNormalizedNameAndIgnoresRevokedMembership()
    {
        using var db = Context(null, [Person(3, "Друг клиент"), Person(7, " клиент   НА дребно ")],
            [new() { PartnerN = 7, IsActive = false }]);
        Assert.Equal(7, (await RetailPartnerRegistry.ResolveAsync(db))?.N);
    }

    [Fact]
    public async Task ConfiguredPartnerKeepsItsIdentityAfterRename()
    {
        using var db = Context(3, [Person(3, "Преименуван"), Person(7, RetailPartnerRegistry.DefaultName)]);
        Assert.Equal(3, (await RetailPartnerRegistry.ResolveAsync(db))?.N);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    public async Task UnavailableSelectionDoesNotFallBackToAnotherPartner(int selected)
    {
        var inactive = Person(2, "Неактивен");
        inactive.IsActive = false;
        var site = Person(3, "Фирмен обект");
        site.CompanyPartnerN = 8;
        using var db = Context(selected, [inactive, site, Person(4, "Личен"), Person(7, RetailPartnerRegistry.DefaultName)],
            [new() { PartnerN = 4, IsActive = true }]);
        Assert.Equal(7, Assert.Single(RetailPartnerRegistry.Eligible(db)).N);
        Assert.Null(await RetailPartnerRegistry.ResolveAsync(db));
    }

    [Fact]
    public async Task DefaultNameAloneCannotOverrideActiveMembership()
    {
        using var db = Context(null, [Person(7, RetailPartnerRegistry.DefaultName)], [new() { PartnerN = 7 }]);
        Assert.Null(await RetailPartnerRegistry.ResolveAsync(db));
    }

    private static Partner Person(int n, string name) =>
        new() { N = n, SiteName = name, NormalizedSiteName = PartnerCatalogRules.Key(name)! };

    private static ShopDbContext Context(int? selected, Partner[] partners, PartnerAccountLink[]? links = null) =>
        new(new DbContextOptions<ShopDbContext>())
        {
            Partners = StaffAccessTestContext.CreateSet(partners),
            Stores = StaffAccessTestContext.CreateSet<Store>([]),
            PartnerAccountLinks = StaffAccessTestContext.CreateSet(links ?? []),
            RetailPartnerRegisters = StaffAccessTestContext.CreateSet<RetailPartnerRegister>([new() { PartnerN = selected }])
        };
}
