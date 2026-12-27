using Algara.Data.Data;
using Algara.Identity.Authorization;
using Algara.Identity.Data;
using Algara.UnitTests.Controllers;
using Algara.Web.Authorization;
using Algara.Web.Services.Payments;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Algara.UnitTests.Identity;

public sealed class DocumentPermissionTests
{
    [Fact]
    public void DocumentAccessIsExplicitAndEveryPrerequisiteIsDefinedAndAcyclic()
    {
        var documents = PermissionCatalog.All.Where(d => PermissionCatalog.IsDocumentPermission(d.Key)).ToList();
        Assert.Equal(20, documents.Count);
        foreach (var role in new[] { StaffRoles.OrderManager, StaffRoles.Moderator, StaffRoles.CatalogEditor, "Custom:Склад" })
            Assert.DoesNotContain(PermissionCatalog.DefaultGrants(role), PermissionCatalog.IsDocumentPermission);
        foreach (var definition in documents)
        {
            Assert.Contains(definition.Key, PermissionCatalog.DefaultGrants(StaffRoles.Admin));
            Check(definition.Key, []);
        }

        static void Check(string key, HashSet<string> path)
        {
            Assert.True(path.Add(key), key);
            Assert.NotNull(PermissionCatalog.Find(key));
            foreach (var required in PermissionCatalog.RequiredGrants(key)) Check(required, path);
            path.Remove(key);
        }
    }

    [Theory]
    [InlineData("Sales.Issue", "Sales.View")]
    [InlineData("Sales.Handover", "Orders.View")]
    [InlineData("Warehouse.Revalue", "Prices.Cost")]
    [InlineData("Warehouse.Revalue", "Warehouse.Transfer")]
    [InlineData("Suppliers.Return", "Warehouse.View")]
    [InlineData("Suppliers.Correct", "Suppliers.Invoices")]
    [InlineData("Suppliers.Settle", "Payments.Correct")]
    [InlineData("Suppliers.Invoices", "Prices.Purchase")]
    public void DocumentPrerequisites(string key, string required) =>
        Assert.Contains(required, PermissionCatalog.RequiredGrants(key));

    [Theory]
    [InlineData("Prices.Cost", "Warehouse.View", "Prices.Purchase")]
    [InlineData("Prices.Purchase", "Suppliers.View", "Prices.Cost")]
    [InlineData("Sales.Cancel", "Sales.View", "Sales.Issue")]
    [InlineData("Sales.Correct", "Sales.View", "Sales.Cancel")]
    [InlineData("Sales.Issue", "Sales.View", "Sales.Correct")]
    public async Task GrantsAreIndependent(string key, string prerequisite, string denied)
    {
        using var db = new StaffAccessTestContext(StaffRoles.Moderator, [key, prerequisite]);
        var service = new StaffAccessService(db);
        var user = StaffAccessTestContext.Principal();
        Assert.True(await service.HasPermissionAsync(user, key));
        Assert.False(await service.HasPermissionAsync(user, denied));
        Assert.False(await service.HasPermissionAsync(user, PermissionCatalog.Settings.Manage));
    }

    [Fact]
    public async Task CheckTransitivePrerequisitesAcrossRolesAndAfterRevocation()
    {
        using var db = new StaffAccessTestContext(StaffRoles.Moderator,
            ["Suppliers.Invoices", "Suppliers.Correct", "Suppliers.View"]);
        var user = StaffAccessTestContext.Principal();
        Assert.False(await new StaffAccessService(db).HasPermissionAsync(user, "Suppliers.Correct"));
        var role = new ApplicationRole { N = 2, Name = "Custom:Снабдяване" };
        db.Assignments.Add(new UserRole { RoleN = role.N, Role = role, UserN = db.PrimaryUser.N, User = db.PrimaryUser });
        db.Grants.Add(new RolePermission { RoleN = role.N, Role = role, PermissionKey = "Prices.Purchase" });
        Assert.True(await new StaffAccessService(db).HasPermissionAsync(user, "Suppliers.Correct"));
        db.Assignments.RemoveAll(a => a.RoleN == role.N);
        Assert.False(await new StaffAccessService(db).HasPermissionAsync(user, "Suppliers.Correct"));
    }

    [Theory]
    [InlineData(true, "Sales.View", "Warehouse.View", true)]
    [InlineData(true, "Warehouse.View", "Sales.View", true)]
    [InlineData(true, "Warehouse.View", "Suppliers.View", false)]
    [InlineData(false, "Sales.View", "Warehouse.View", false)]
    [InlineData(false, "Warehouse.View", "Sales.View", false)]
    [InlineData(false, "Sales.View", "Sales.Issue", true)]
    public async Task SharedEntryPointsDoNotChangeTheDefaultAllPolicy(bool any, string first, string last, bool allowed)
    {
        using var db = new StaffAccessTestContext(StaffRoles.Moderator, ["Sales.View", "Sales.Issue"]);
        RequirePermissionAttribute attribute = any
            ? new RequireAnyPermissionAttribute(first, last)
            : new RequirePermissionAttribute(first, last);
        var policy = await new StaffPolicyProvider(Options.Create(new AuthorizationOptions())).GetPolicyAsync(attribute.Policy!);
        var requirement = Assert.Single(policy!.Requirements.OfType<PermissionRequirement>());
        var context = new AuthorizationHandlerContext([requirement], StaffAccessTestContext.Principal(), null);
        await new StaffAuthorizationHandler(new StaffAccessService(db), new HttpContextAccessor()).HandleAsync(context);
        Assert.Equal(allowed, context.HasSucceeded);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void LedgerRestrictsSourcesBeforeComputingTotals(bool suppliers, bool sales)
    {
        using var db = new ShopDbContext(new DbContextOptionsBuilder<ShopDbContext>().UseSqlServer().Options);
        var rows = PaymentRegisterQuery.Rows(db, 3, suppliers, sales);
        foreach (var sql in new[] { rows.ToQueryString(), PaymentRegisterQuery.Subtotals(rows).ToQueryString() })
        {
            Assert.Contains("[OrderPayments]", sql);
            Assert.Equal(suppliers, sql.Contains("[SupplierPayments]"));
            Assert.Equal(sales, sql.Contains("[StandalonePayments]"));
        }
    }
}
