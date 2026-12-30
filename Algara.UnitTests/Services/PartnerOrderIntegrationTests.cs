using Algara.Data.Data;
using Algara.Data.Models;
using Algara.Identity.Models;
using Algara.UnitTests.Controllers;
using Algara.Web.Controllers;
using Algara.Web.Services;
using Algara.Web.Services.Checkout;
using Algara.Web.Services.Shipping;
using Algara.Web.Services.Shipping.Carriers;
using Algara.Web.ViewModels.Admin;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Moq;

namespace Algara.UnitTests.Services;

public sealed class PartnerOrderIntegrationTests
{
    private static Partner Company() => new()
    {
        N = 10, CompanyPartnerN = 10, SiteName = "Орех ООД", NormalizedSiteName = "ОРЕХ ООД", Code = "000010",
        RegistrationNumber = "123456789", CountryCode = "BG", RegistrationType = "EIK", VatNumber = "BG123456789",
        AllowAccountLinks = true
    };

    private static Partner Branch(Partner company) => new()
    {
        N = 20, CompanyPartnerN = company.N, Company = company, SiteName = "Салон", NormalizedSiteName = "САЛОН",
        City = "Варна", Address = "ул. Море 7", Code = "000020", AllowAccountLinks = true
    };

    private static PartnerAccountLink Link(Partner p, int userN) =>
        new() { PartnerN = p.N, Partner = p, UserN = userN, CanViewSiteOrders = true };

    [Fact]
    public void SnapshotKeepsTheSelectedSiteAndItsTitularRegistrationWithoutReusingLegacyCompanyIds()
    {
        var company = Company();
        var branch = Branch(company);
        foreach (var partner in new[] { company, branch })
        {
            var snapshot = OrderSnapshotJson.Read(OrderPartnerSnapshot.Create(partner));
            Assert.Equal(partner.Code, snapshot.Text("Code"));
            Assert.Equal(partner.SiteName, snapshot.Text("SiteName"));
            Assert.Equal((int)PartnerKind.CompanySite, snapshot.Field("Kind").GetInt32());
            Assert.Equal(company.N, snapshot.Field("CompanyPartnerN").GetInt32());
            Assert.Equal(company.SiteName, snapshot.Text("CompanyName"));
            Assert.Equal(company.RegistrationNumber, snapshot.Text("RegistrationNumber"));
            Assert.Equal(company.VatNumber, snapshot.Text("VatNumber"));
            Assert.False(snapshot.TryGetProperty("CompanyN", out _));
        }
        var person = OrderSnapshotJson.Read(OrderPartnerSnapshot.Create(new Partner { N = 42 }));
        Assert.Equal((int)PartnerKind.Person, person.Field("Kind").GetInt32());
        Assert.Null(person.Text("CompanyName"));
        branch.Company = null;
        Assert.Throws<InvalidOperationException>(() => OrderPartnerSnapshot.Create(branch));
    }

    [Theory]
    [InlineData(10, 20)]
    [InlineData(20, 10)]
    public async Task SiteSharingAndCheckoutChoicesAreScopedToTheLinkedPartner(int selectedN, int otherN)
    {
        var company = Company();
        var branch = Branch(company);
        var selected = selectedN == company.N ? company : branch;
        var link = Link(selected, 1);
        using var db = new ShopDbContext(new DbContextOptions<ShopDbContext>())
        {
            Stores = StaffAccessTestContext.CreateSet<Store>([]),
            PartnerAccountLinks = StaffAccessTestContext.CreateSet<PartnerAccountLink>([link, Link(company, 2), Link(branch, 2)]),
            Orders = StaffAccessTestContext.CreateSet<Order>([
                new() { N = 1, PartnerN = company.N, UserN = 2 },
                new() { N = 2, PartnerN = branch.N, UserN = 2 },
                new() { N = 3, UserN = 1 }])
        };
        var choice = Assert.Single(await CustomerOrderAccess.SitesAsync(db, 1, default));
        Assert.Equal(selectedN, choice.N);
        Assert.Equal(selected == company ? "Орех ООД" : "Салон · Варна · ул. Море 7", choice.Label);
        Assert.Equal(selectedN, Assert.Single(CustomerOrderAccess.OrderList(db, 1, false, null)).PartnerN);
        Assert.Empty(CustomerOrderAccess.OrderList(db, 1, false, otherN));
        var details = CustomerOrderAccess.OrdersForDetails(db, 1, true);
        Assert.Equal(selectedN, Assert.Single(details, o => o.UserN != 1).PartnerN);
        link.CanViewSiteOrders = false;
        Assert.Equal(3, Assert.Single(CustomerOrderAccess.OrdersForDetails(db, 1, true)).N);
        selected.IsActive = false;
        Assert.Empty(await CustomerOrderAccess.SitesAsync(db, 1, default));
    }

    [Fact]
    public void DossierSearchFindsBothRolesByRegistrationAndExcludesTheRetailPartner()
    {
        var company = Company();
        company.Company = company;
        var branch = Branch(company);
        var retail = new Partner { N = 30, SiteName = "Магазин", NormalizedSiteName = "МАГАЗИН" };
        using var db = new ShopDbContext(new DbContextOptions<ShopDbContext>())
        {
            Partners = StaffAccessTestContext.CreateSet<Partner>([company, branch, retail]),
            Stores = StaffAccessTestContext.CreateSet<Store>([]),
            PartnerAccountLinks = StaffAccessTestContext.CreateSet<PartnerAccountLink>([]),
            RetailPartnerRegisters = StaffAccessTestContext.CreateSet<RetailPartnerRegister>([new() { PartnerN = retail.N }])
        };
        var choices = PartnerSelection.AvailableForLinking(db, [], false);
        Assert.Equal(new[] { company.N, branch.N }, PartnerSelection.Matching(choices, "ЕИК №123 456 789").Select(p => p.N));
        Assert.Equal(branch.N, Assert.Single(PartnerSelection.Matching(choices, "Код 000020")).N);
        Assert.Empty(PartnerSelection.Matching(choices, "Магазин"));
        var remaining = PartnerSelection.AvailableForLinking(db, [company.N], true);
        Assert.Equal(branch.N, Assert.Single(PartnerSelection.Matching(remaining, "Орех")).N);
    }

    [Fact]
    public async Task NewOrderUsesOnlyTheRequestedPartnerAndItsAccountAndNeverDefaultsAStaleLinkToRetail()
    {
        var company = Company();
        var branch = Branch(company);
        var retail = new Partner { N = 30 };
        using var db = new ShopDbContext(new DbContextOptions<ShopDbContext>())
        {
            Partners = StaffAccessTestContext.CreateSet<Partner>([company, branch, retail]),
            Stores = StaffAccessTestContext.CreateSet<Store>([]),
            PartnerAccountLinks = StaffAccessTestContext.CreateSet<PartnerAccountLink>([Link(company, 41), Link(branch, 42)]),
            RetailPartnerRegisters = StaffAccessTestContext.CreateSet<RetailPartnerRegister>([new() { PartnerN = retail.N }]),
            ServiceProductRegisters = StaffAccessTestContext.CreateSet<ServiceProductRegister>([])
        };
        using var identity = new StaffAccessTestContext();
        identity.CourierConfigurations = StaffAccessTestContext.CreateSet<CourierConfiguration>([]);
        identity.Users = StaffAccessTestContext.CreateSet<ApplicationUser>([identity.PrimaryUser,
            new() { N = 41, FirstName = "Иван", IsActive = true }, new() { N = 42, FirstName = "Мария", IsActive = true }]);
        var delivery = new Mock<IDeliverySettingsReader>();
        delivery.Setup(x => x.GetTransportAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new TransportQuoteSettings(FreeSettlementCodes: "56784"));
        using var services = new ServiceCollection().AddSingleton(TimeProvider.System)
            .AddSingleton(delivery.Object).AddSingleton(Mock.Of<ICourierGateway>())
            .AddSingleton<ISettlementLookup>(TestSettlements.Instance).AddScoped<DeliveryQuoteService>().BuildServiceProvider();
        var http = new DefaultHttpContext { User = StaffAccessTestContext.Principal(), RequestServices = services };
        using var controller = new AdminController(db, identity, null!, null!, null!, null!, null!, null!, null!, null!)
        {
            ControllerContext = new() { HttpContext = http }, TempData = new TempDataDictionary(http, Mock.Of<ITempDataProvider>())
        };
        var tokens = new CheckoutTokens(new EphemeralDataProtectionProvider(), TimeProvider.System);
        async Task<StaffOrderForm> Draft(int? n)
        {
            var view = Assert.IsType<ViewResult>(await controller.OrderCreate(tokens, n));
            return Assert.IsType<StaffOrderForm>(view.Model);
        }
        Assert.Equal(30, (await Draft(null)).PartnerN);
        var main = await Draft(company.N);
        Assert.True(main.AllowOwnTransport);
        Assert.Empty(main.EnabledCouriers);
        Assert.Equal((10, (int?)41, "Иван"), (main.PartnerN, main.CustomerUserN, main.ContactName));
        var site = await Draft(branch.N);
        Assert.Equal((20, (int?)42, "Мария"), (site.PartnerN, site.CustomerUserN, site.ContactName));
        db.Stores = StaffAccessTestContext.CreateSet<Store>([new() { N = branch.N }]);
        Assert.IsType<NotFoundResult>(await controller.OrderCreate(tokens, branch.N));
        var matches = Assert.IsType<JsonResult>(await controller.StaffOrderSearch(branch.Code, "partners"));
        Assert.Empty(Assert.IsAssignableFrom<IEnumerable<object>>(matches.Value));
        db.Stores = StaffAccessTestContext.CreateSet<Store>([]);
        branch.IsActive = false;
        Assert.IsType<NotFoundResult>(await controller.OrderCreate(tokens, branch.N));
        Assert.IsType<NotFoundResult>(await controller.OrderCreate(tokens, 999));
        Assert.IsType<BadRequestResult>(await controller.OrderCreate(tokens, 0));
    }

    [Fact]
    public async Task StoreDoesNotGrantCustomerAccessEvenWithStaleLinksAndOrdinarySitesOfSameCompanyStillWork()
    {
        var company = Company();
        var site = Branch(company);
        var warehouse = new Partner { N = 30, SiteName = "Цех", CompanyPartnerN = company.N, AllowAccountLinks = true };
        var stale = Link(warehouse, 1);
        stale.CanManageSiteOrderAccess = true;
        using var db = new ShopDbContext(new DbContextOptions<ShopDbContext>())
        {
            Partners = StaffAccessTestContext.CreateSet<Partner>([company, site, warehouse]),
            Stores = StaffAccessTestContext.CreateSet<Store>([new() { N = warehouse.N }]),
            PartnerAccountLinks = StaffAccessTestContext.CreateSet<PartnerAccountLink>([stale, Link(warehouse, 2), Link(site, 1)]),
            Orders = StaffAccessTestContext.CreateSet<Order>([new() { N = 1, PartnerN = warehouse.N, UserN = 2 }]),
            RetailPartnerRegisters = StaffAccessTestContext.CreateSet<RetailPartnerRegister>([new()])
        };
        Assert.Equal(new[] { company.N, site.N }, PartnerSelection.AvailableForLinking(db, [], false).Select(p => p.N));
        Assert.Equal(site.N, await db.UnambiguousPartnerAsync(1));
        Assert.Equal(site.N, Assert.Single(await CustomerOrderAccess.SitesAsync(db, 1, default)).N);
        Assert.Empty(await CustomerOrderAccess.SitesAsync(db, 1, default, managedOnly: true));
        Assert.Empty(CustomerOrderAccess.OrdersForDetails(db, 1, true));
        Assert.Empty(CustomerOrderAccess.OrderList(db, 1, false, warehouse.N));
        using var invitations = new AdminPartnerInvitationsController(null!, db, null!, null!)
        {
            ControllerContext = new() { HttpContext = new DefaultHttpContext() }
        };
        Assert.IsType<NotFoundResult>(await invitations.Index(warehouse.N));
        using var terms = new AdminPartnerPaymentTermsController(db, null!)
        {
            TempData = new TempDataDictionary(new DefaultHttpContext(), Mock.Of<ITempDataProvider>())
        };
        Assert.IsType<NotFoundResult>(await terms.Index(warehouse.N));
        Assert.IsType<ViewResult>(await terms.Index(site.N));
    }

    [Fact]
    public async Task PartnerEditorIdentifiesProtectedCompanyAndStoreButKeepsOtherSitesEditable()
    {
        var company = Company();
        var site = Branch(company);
        var warehouse = new Partner { N = 30, SiteName = "Цех", CompanyPartnerN = company.N };
        using var db = new ShopDbContext(new DbContextOptions<ShopDbContext>())
        {
            Partners = StaffAccessTestContext.CreateSet<Partner>([company, site, warehouse]),
            Stores = StaffAccessTestContext.CreateSet<Store>([new() { N = warehouse.N }]),
            OwnCompanyRegisters = StaffAccessTestContext.CreateSet<OwnCompanyRegister>([new() { CompanyN = company.N }]),
            PartnerGroups = StaffAccessTestContext.CreateSet<PartnerGroup>([]),
            PartnerAccountLinks = StaffAccessTestContext.CreateSet<PartnerAccountLink>([]),
            PartnerCatalogChanges = StaffAccessTestContext.CreateSet<PartnerCatalogChange>([]),
            RetailPartnerRegisters = StaffAccessTestContext.CreateSet<RetailPartnerRegister>([new()])
        };
        using var identity = new StaffAccessTestContext();
        using var services = identity.AddServices(new ServiceCollection()).BuildServiceProvider();
        var http = new DefaultHttpContext { User = StaffAccessTestContext.Principal(), RequestServices = services };
        using var controller = new AdminController(db, identity, null!, null!, null!, null!, null!, null!, null!, null!)
        {
            ControllerContext = new() { HttpContext = http }, TempData = new TempDataDictionary(http, Mock.Of<ITempDataProvider>())
        };
        async Task<PartnerForm> Edit(int n) =>
            Assert.IsType<PartnerForm>(Assert.IsType<ViewResult>(await controller.PartnerEdit(n)).Model);
        Assert.True((await Edit(company.N)).IsOwnCompany);
        var storeForm = await Edit(warehouse.N);
        Assert.True(storeForm.IsStore);
        Assert.False(storeForm.CanManageInvitations);
        Assert.False(storeForm.CanCreateCompany);
        Assert.Equal(company.SiteName, storeForm.CompanyName);
        var ordinaryForm = await Edit(site.N);
        Assert.False(ordinaryForm.IsStore);
        Assert.False(ordinaryForm.IsOwnCompany);
        Assert.True(ordinaryForm.CanManageInvitations);
    }

    [Fact]
    public async Task LegacyCompanyBookmarksUseTheMigrationMapAndNeverAssumeMatchingPartnerNumbers()
    {
        using var db = new ShopDbContext(new DbContextOptions<ShopDbContext>())
        {
            PartnerCatalogChanges = StaffAccessTestContext.CreateSet<PartnerCatalogChange>([
                new() { EntityType = "CompanyMap", EntityN = 3, AfterJson = "10" },
                new() { EntityType = "Partner", EntityN = 3, AfterJson = "{}" }
            ])
        };
        using var controller = new AdminController(db, null!, null!, null!, null!, null!, null!, null!, null!, null!)
        {
            ControllerContext = new() { HttpContext = new DefaultHttpContext() }
        };
        var details = Assert.IsType<RedirectToActionResult>(await controller.CompanyDetails(3));
        Assert.Equal(nameof(AdminController.PartnerDetails), details.ActionName);
        Assert.Equal(10, details.RouteValues!["n"]);
        Assert.IsType<NotFoundResult>(await controller.CompanyDetails(10));
        Assert.IsType<NotFoundResult>(await controller.PartnerCreate(companyN: 10));
        Assert.IsType<NotFoundResult>(await controller.Partners(companyN: 10));
        Assert.IsType<BadRequestResult>(await controller.PartnerCreate(companyN: 3, companyPartnerN: 10));
    }

    [Fact]
    public void SqlServerTranslatesSelfReferencesForSearchAndCheckoutWithoutConnecting()
    {
        using var db = new ShopDbContext(new DbContextOptionsBuilder<ShopDbContext>().UseSqlServer().Options);
        var search = PartnerSelection.Matching(PartnerSelection.AvailableForLinking(db, [8], true), "ЕИК 123456789").ToQueryString();
        Assert.Contains("[RegistrationNumber]", search);
        Assert.Contains("[Stores]", search);
        Assert.Contains("[CompanyPartnerN]", search);
        Assert.DoesNotContain("[Companies]", search);
        var checkout = CustomerOrderAccess.SiteMemberships(db).AsNoTracking()
            .Include(link => link.Partner).ThenInclude(p => p.Company).Take(2).ToQueryString();
        Assert.Contains("[CompanyPartnerN] IS NOT NULL", checkout);
        Assert.Contains("[AllowAccountLinks]", checkout);
        Assert.Contains("[Stores]", checkout);
    }
}
