using System.ComponentModel.DataAnnotations;
using System.Reflection;
using Algara.Data.Data;
using Algara.Data.Models;
using Algara.Web.Controllers;
using Algara.Web.ViewModels.Admin;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;

namespace Algara.UnitTests.Models;

public class PartnerCatalogTests
{
    [Theory]
    [InlineData("  ЕИК: 012 345 678  ", "012345678")]
    [InlineData("булстат № 123 000 111", "123000111")]
    [InlineData("ЕИК BG 123 000 111", "123000111")]
    [InlineData("BG123456789", "123456789")]
    [InlineData("еик", "ЕИК")]
    [InlineData("BG128-AB", "BG128-AB")]
    [InlineData("  ", null)]
    public void SearchRecognizesCompanyIdentifierLabelsWithoutChangingStorage(string input, string? expected)
    {
        Assert.Equal(expected, PartnerCatalogRules.SearchIdentifier(input));
        Assert.Equal("BG123456789", PartnerCatalogRules.Identifier("BG123456789"));
        Assert.Equal("01234", PartnerCatalogRules.SearchCode("Код № 01-234"));
    }

    [Theory]
    [InlineData(nameof(AdminController.PartnerDetails), "Partners.View")]
    [InlineData(nameof(AdminController.CompanyDetails), "Companies.View")]
    public void CatalogPreviewUsesReadPermissionAndRouteIdentity(string name, string permission)
    {
        var method = typeof(AdminController).GetMethod(name)!;
        Assert.NotNull(method.GetCustomAttribute<HttpGetAttribute>());
        Assert.NotNull(method.GetParameters().Single(p => p.Name == "n").GetCustomAttribute<FromRouteAttribute>());
        Assert.Equal(permission, Assert.Single(method.GetCustomAttributes<Algara.Web.Authorization.RequirePermissionAttribute>()
            .SelectMany(a => a.Permissions)));
    }

    [Theory]
    [InlineData("0888 123 456", "+359888123456")]
    [InlineData("+359 (888) 123-456", "+359888123456")]
    [InlineData("00359.888.123.456", "+359888123456")]
    [InlineData("02 123 4567", "+35921234567")]
    [InlineData("+44 20 1234 5678", "+442012345678")]
    [InlineData("0044 20 1234 5678", "+442012345678")]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void EquivalentPhoneFormatsHaveOneCanonicalValue(string? input, string? expected)
    {
        Assert.True(PartnerCatalogRules.TryPhone(input, out var phone));
        Assert.Equal(expected, phone);
        Assert.True(PartnerCatalogRules.TryPartnerPhone(input, out var partnerPhone));
        Assert.Equal(expected, partnerPhone);
    }

    [Theory]
    [InlineData("0888123456 / 0888654321")]
    [InlineData("0888123456 ext 5")]
    [InlineData("888123456")]
    [InlineData("+359+888123456")]
    [InlineData("+000000000")]
    [InlineData("+359")]
    [InlineData("+1234567890123456")]
    [InlineData("+３５９８８８１２３４５６")]
    public void InvalidOrMultiplePhonesAreRejected(string input)
    {
        Assert.False(PartnerCatalogRules.TryPhone(input, out _));
        Assert.False(PartnerCatalogRules.TryPartnerPhone(input, out _));
    }

    [Theory]
    [InlineData("0")]
    [InlineData(" 0 ")]
    public void ZeroPhoneAppliesToAllPartnersButNotToGeneralPhoneValidation(string input)
    {
        Assert.True(PartnerCatalogRules.TryPartnerPhone(input, out var phone));
        Assert.Equal("0", phone);
        Assert.False(PartnerCatalogRules.TryPhone(input, out _));
        Assert.Empty(Validate(new PartnerForm { SiteName = "Клиент на дребно", Code = "999999", Phone = input }));
        Assert.Empty(Validate(new PartnerForm { SiteName = "Фирма ООД", IsCompany = true, CountryCode = "BG",
            RegistrationType = "EIK", Phone = input }));
    }

    [Fact]
    public void NameKeyIgnoresCaseRepeatedSpacesAndCanonicalUnicodeComposition()
    {
        Assert.Equal("ИВАН ПЕТРОВ", PartnerCatalogRules.Key("  Иван\t Петров  "));
        Assert.Equal(PartnerCatalogRules.Key("Йоан"), PartnerCatalogRules.Key("И\u0306оан"));
        Assert.Null(PartnerCatalogRules.Key(" \t "));
    }

    [Theory]
    [InlineData("Иван")]
    [InlineData("Иван Петров")]
    [InlineData("Иван Георгиев Петров")]
    [InlineData("Фирма – обект Варна")]
    [InlineData("Клиент на дребно")]
    public void OneNameIsSufficientWithoutPhoneCompanyOrAddress(string name)
        => Assert.Empty(Validate(new PartnerForm { SiteName = name }));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  \t ")]
    public void EveryPartnerRequiresOneNonblankName(string? name)
    {
        var form = new PartnerForm { SiteName = name! };
        Assert.Contains(Validate(form), e => e.MemberNames.Contains(nameof(PartnerForm.SiteName)));
    }

    [Fact]
    public void NameLimitPreservesAllThreeLegacyNameComponentsWithoutTruncation()
    {
        var fullLegacyName = string.Join(" ", Enumerable.Repeat(new string('А', 100), 3));
        Assert.Empty(Validate(new PartnerForm { SiteName = fullLegacyName }));
        Assert.Empty(Validate(new PartnerForm { SiteName = new string('Б', 400) }));
        Assert.Contains(Validate(new PartnerForm { SiteName = new string('Б', 401) }),
            e => e.MemberNames.Contains(nameof(PartnerForm.SiteName)));
    }

    [Fact]
    public void CompanyCanBeAddedChangedAndRemovedFromTheSamePartnerForm()
    {
        var form = new PartnerForm { N = 12, SiteName = "Обект" };
        Assert.Empty(Validate(form));
        form.CompanyPartnerN = 1;
        Assert.Empty(Validate(form));
        form.CompanyPartnerN = 2;
        Assert.Empty(Validate(form));
        form.CompanyPartnerN = null;
        Assert.Empty(Validate(form));
    }

    [Fact]
    public void UnifiedDisplayNameDoesNotResurrectLegacyPersonFields()
    {
        var partner = new Partner
        {
            N = 5, SiteName = "Иван Петров – Варна"
        };
        Assert.Equal(partner.SiteName, partner.DisplayName);
        Assert.Equal(PartnerKind.Person, partner.Kind);
        Assert.False(partner.IsCompany);
        partner.CompanyPartnerN = 8;
        Assert.False(partner.IsCompany);
        Assert.Equal(PartnerKind.CompanySite, partner.Kind);
        partner.CompanyPartnerN = 5;
        Assert.True(partner.IsCompany);
        Assert.Equal(PartnerKind.CompanySite, partner.Kind);
        Assert.Equal(partner.SiteName, partner.DisplayName);
    }

    [Theory]
    [InlineData("000001", true)]
    [InlineData("123", true)]
    [InlineData("", false)]
    [InlineData("12A", false)]
    [InlineData("１２３", false)]
    [InlineData("1 23", false)]
    public void CodesPreserveLeadingZeroesAndAcceptOnlyCurrentNumericFormat(string code, bool valid)
        => Assert.Equal(valid, PartnerCatalogRules.IsCode(code));

    [Theory]
    [InlineData(1, 1, true)]
    [InlineData(1, 3, true)]
    [InlineData(2, 3, true)]
    [InlineData(3, 1, false)]
    [InlineData(1, 0, false)]
    [InlineData(2, 4, false)]
    [InlineData(0, 4, true)]
    [InlineData(-1, 0, false)]
    public void MovingGroupsCannotIntroduceSelfOrIndirectCycles(int group, int? parent, bool cycle)
        => Assert.Equal(cycle, PartnerCatalogRules.WouldCreateCycle(Groups(), group, parent));

    [Fact]
    public void DescendantScopeDoesNotIncludeSiblingsOrUnrelatedBranches()
        => Assert.Equal(new[] { 2, 3 }, PartnerCatalogRules.Descendants(Groups(), 2).Order());

    [Fact]
    public void RootDescendantsIncludeEveryBranchAndTheRootItself()
        => Assert.Equal(new[] { 0, 1, 2, 3, 4 }, PartnerCatalogRules.Descendants(Groups(), 0).Order());

    [Fact]
    public void TreeCountsIncludeEachGroupAndAllItsDescendantsExactlyOnce()
    {
        var counts = new Dictionary<int, int> { [0] = 3, [1] = 2, [3] = 5, [4] = 7 };
        var rows = PartnerGroupRow.BuildTree(Groups().AsEnumerable().Reverse(), counts);
        Assert.Equal(new[] { 17, 7, 5, 5, 7 }, rows.OrderBy(r => r.N).Select(r => r.Count));
    }

    [Fact]
    public void TreeCountsPropagateFilteredMatchesOnlyToTheirAncestors()
    {
        var counts = new Dictionary<int, int> { [3] = 1 };
        var rows = PartnerGroupRow.BuildTree(Groups(), counts);
        Assert.Equal(new[] { 1, 1, 1, 1, 0 }, rows.OrderBy(r => r.N).Select(r => r.Count));
    }

    [Fact]
    public void ExistingCorruptCycleCannotHangTreeChecks()
    {
        var groups = Groups();
        groups.Single(g => g.N == 1).ParentN = 3;
        Assert.True(PartnerCatalogRules.WouldCreateCycle(groups, 4, 2));
        Assert.Equal(3, PartnerCatalogRules.Descendants(groups, 1).Count);
    }

    [Fact]
    public void CatalogStartsWithTheTreeAndNewPartnersStillDefaultToTheRootGroup()
    {
        var form = new PartnerForm();
        var model = new PartnerListModel();
        Assert.Equal(0, form.GroupN);
        Assert.Equal(0, new Partner().GroupN);
        Assert.Null(model.GroupN);
        Assert.True(model.GroupsOnly);
        Assert.Null(model.All);
        Assert.False(model.ShowAll);
        Assert.False(model.IncludeChildren);
        var action = typeof(AdminController).GetMethod(nameof(AdminController.Partners))!;
        Assert.Null(action.GetParameters().Single(p => p.Name == "groupN").DefaultValue);
        Assert.Equal(false, action.GetParameters().Single(p => p.Name == "includeChildren").DefaultValue);
        Assert.Null(action.GetParameters().Single(p => p.Name == "all").DefaultValue);
    }

    [Theory]
    [InlineData(null, true, false)]
    [InlineData(true, true, true)]
    [InlineData(false, false, false)]
    public void PartnerSearchTemporarilyShowsAllUnlessTheSwitchWasSet(bool? choice, bool during, bool after)
    {
        var catalog = new PartnerListModel { GroupN = 0, Search = "Иван", All = choice, IncludeChildren = true };
        Assert.Equal(during, catalog.ShowAll);
        Assert.False(catalog.GroupsOnly);
        catalog.Search = null;
        Assert.Equal(after, catalog.ShowAll);
        Assert.Equal(0, catalog.GroupN);
        Assert.True(catalog.IncludeChildren);
        Assert.False(catalog.GroupsOnly);
    }

    [Fact]
    public void TurningOffShowAllDuringSearchWaitsForAGroupBeforeDisplayingRows()
    {
        var catalog = new PartnerListModel { Search = "др" };
        Assert.True(catalog.ShowAll);
        Assert.False(catalog.GroupsOnly);
        catalog.All = false;
        Assert.False(catalog.ShowAll);
        Assert.True(catalog.GroupsOnly);
        Assert.Equal("др", catalog.Search);
        catalog.GroupN = 0;
        Assert.False(catalog.GroupsOnly);
        Assert.False(catalog.ShowAll);
    }

    [Fact]
    public void OtherPartnerFiltersKeepOnlyTheTreeVisibleUntilAGroupIsSelected()
    {
        var catalog = new PartnerListModel { Kind = "site", Active = true, CompanyPartnerN = 8 };
        Assert.False(catalog.ShowAll);
        Assert.True(catalog.GroupsOnly);
        catalog.Search = "обект";
        Assert.True(catalog.ShowAll);
        Assert.False(catalog.GroupsOnly);
        catalog.Search = null;
        Assert.False(catalog.ShowAll);
        Assert.True(catalog.GroupsOnly);
        catalog.GroupN = 7;
        Assert.False(catalog.GroupsOnly);
    }

    [Fact]
    public void SchemaGuaranteesGlobalNameAndCodeUniquenessIncludingInactiveRows()
    {
        using var db = Context();
        var model = db.GetService<IDesignTimeModel>().Model;
        var partner = model.FindEntityType(typeof(Partner))!;
        var identity = partner.GetIndexes().Single(i => i.Properties.Count == 1 && i.Properties[0].Name == nameof(Partner.NormalizedSiteName));
        Assert.True(identity.IsUnique);
        Assert.Null(identity.GetFilter());
        Assert.DoesNotContain(partner.GetIndexes(), i => i.GetDatabaseName() is "IX_Partners_PersonIdentity" or "IX_Partners_CompanySite");
        Assert.DoesNotContain(partner.GetForeignKeys(), fk => fk.PrincipalEntityType.GetTableName() == "Users");
        Assert.True(partner.GetIndexes().Single(i => i.Properties.Count == 1 && i.Properties[0].Name == "Code").IsUnique);
        Assert.False(partner.FindProperty(nameof(Partner.SiteName))!.IsNullable);
        Assert.False(partner.FindProperty(nameof(Partner.NormalizedSiteName))!.IsNullable);
        Assert.Equal(400, partner.FindProperty(nameof(Partner.SiteName))!.GetMaxLength());
        Assert.Equal(400, partner.FindProperty(nameof(Partner.NormalizedSiteName))!.GetMaxLength());
        Assert.True(partner.FindProperty("RowVersion")!.IsConcurrencyToken);
        Assert.DoesNotContain(model.GetEntityTypes(), t => t.GetTableName() == "Companies");
        Assert.True(model.FindEntityType(typeof(PartnerGroup))!.FindProperty("RowVersion")!.IsConcurrencyToken);
    }

    [Fact]
    public void EveryPartnerBelongsToAGroupButCompanyAndPhoneRemainOptional()
    {
        using var db = Context();
        var partner = db.GetService<IDesignTimeModel>().Model.FindEntityType(typeof(Partner))!;
        Assert.False(partner.FindProperty(nameof(Partner.GroupN))!.IsNullable);
        Assert.True(partner.GetForeignKeys().Single(f => f.Properties.Any(p => p.Name == nameof(Partner.GroupN))).IsRequired);
        Assert.True(partner.FindProperty(nameof(Partner.CompanyPartnerN))!.IsNullable);
        Assert.False(partner.GetForeignKeys().Single(f => f.Properties.Any(p => p.Name == nameof(Partner.CompanyPartnerN))).IsRequired);
        Assert.True(partner.FindProperty(nameof(Partner.Phone))!.IsNullable);
    }

    [Fact]
    public void EveryNewWriteRequiresStaffPermissionAndAntiforgeryAndEditsTakeRouteIdentity()
    {
        Assert.Equal("Staff", typeof(AdminController).GetCustomAttribute<AuthorizeAttribute>()!.Policy);
        var names = new[] { "PartnerCreate", "PartnerEdit", "CompanyCreate", "CompanyEdit", "PartnerGroupCreate", "PartnerGroupEdit" };
        var methods = typeof(AdminController).GetMethods().Where(m => names.Contains(m.Name) && m.GetCustomAttribute<HttpPostAttribute>() != null).ToArray();
        Assert.Equal(4, methods.Length);
        Assert.DoesNotContain(methods, m => m.Name.StartsWith("Company", StringComparison.Ordinal));
        foreach (var method in methods)
        {
            Assert.NotNull(method.GetCustomAttribute<ValidateAntiForgeryTokenAttribute>());
            var permissions = method.GetCustomAttributes<Algara.Web.Authorization.RequirePermissionAttribute>().SelectMany(a => a.Permissions).ToArray();
            var module = method.Name.StartsWith("PartnerGroup", StringComparison.Ordinal) ? "PartnerGroups"
                : method.Name.StartsWith("Company", StringComparison.Ordinal) ? "Companies" : "Partners";
            Assert.Contains(module + ".View", permissions);
            Assert.Contains(module + (method.Name.EndsWith("Edit", StringComparison.Ordinal) ? ".Edit" : ".Create"), permissions);
            if (method.Name.EndsWith("Edit", StringComparison.Ordinal))
                Assert.NotNull(method.GetParameters().Single(p => p.Name == "n").GetCustomAttribute<FromRouteAttribute>());
        }
    }

    [Fact]
    public void OneCatalogUsesExpectedColumnsAndDirectCompanyForeignKey()
    {
        using var db = Context();
        var model = db.GetService<IDesignTimeModel>().Model;
        var entity = model.FindEntityType(typeof(Partner))!;
        var table = model.GetRelationalModel().FindTable("Partners", null)!;
        var names = new[] { "N", "Code", "Name", "NormalizedName", "CompanyPartnerN", "GroupN",
            "Phone", "Email", "ContactPerson", "Notes", "DeferredPaymentDays", "DepositExempt", "IsActive",
            "AllowAccountLinks", "RowVersion", "CountryCode", "RegistrationType", "RegistrationNumber",
            "VatNumber", "City", "Address", "TransferRecipient", "TransferIban", "TransferBank", "TransferBic" };
        Assert.Equal(names.Order(), table.Columns.Select(x => x.Name).Order());
        var fk = Assert.Single(entity.GetForeignKeys(), f => f.PrincipalEntityType == entity);
        Assert.Equal(nameof(Partner.CompanyPartnerN), Assert.Single(fk.Properties).Name);
        Assert.Equal(DeleteBehavior.Restrict, fk.DeleteBehavior);
        var index = Assert.Single(entity.GetIndexes(), i => i.Properties.Count == 3);
        Assert.True(index.IsUnique);
        Assert.Equal("[RegistrationNumber] IS NOT NULL", index.GetFilter());
        Assert.Contains(entity.GetDeclaredTriggers(), t => t.ModelName == "TR_Partners_Titular");
        Assert.Contains(entity.GetCheckConstraints(), c => c.Name == "CK_Partners_Registration");
    }

    [Theory]
    [InlineData(true, 5, "BG", "EIK", false)]
    [InlineData(true, 7, "BG", "EIK", false)]
    [InlineData(false, 5, null, null, false)]
    [InlineData(true, null, "БГ", "EIK", false)]
    [InlineData(true, null, "BG", "unknown", false)]
    [InlineData(true, null, "BG", "BULSTAT", true)]
    [InlineData(true, null, "de", "FOREIGN", true)]
    [InlineData(true, null, null, "EIK", false)]
    [InlineData(false, 7, null, null, true)]
    public void TitularAndSiteChoicesAreMutuallyExclusive(bool title, int? owner, string? country, string? type, bool valid)
    {
        var form = new PartnerForm { N = 5, SiteName = "Фирма", IsCompany = title, CompanyPartnerN = owner,
            CountryCode = country, RegistrationType = type };
        Assert.Equal(valid, Validate(form).Count == 0);
    }

    private static List<ValidationResult> Validate(object form)
    {
        var errors = new List<ValidationResult>();
        Validator.TryValidateObject(form, new ValidationContext(form), errors, true);
        return errors;
    }

    private static List<PartnerGroup> Groups() =>
    [
        new() { N = 0 }, new() { N = 1, ParentN = 0 }, new() { N = 2, ParentN = 1 },
        new() { N = 3, ParentN = 2 }, new() { N = 4, ParentN = 0 }
    ];

    private static ShopDbContext Context() => new(new DbContextOptionsBuilder<ShopDbContext>()
        .UseSqlServer("Server=(local);Database=NeverOpenedPartnerUnitTests;Integrated Security=True;TrustServerCertificate=True").Options);
}
