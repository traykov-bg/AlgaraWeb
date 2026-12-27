using System.Reflection;
using Algara.Data.Data;
using Algara.Data.Models;
using Algara.Identity.Authorization;
using Algara.Web.Authorization;
using Algara.Web.Controllers;
using Algara.Web.Services.Warehouse;
using Algara.Web.ViewModels.Admin;
using Microsoft.EntityFrameworkCore;

namespace Algara.UnitTests.Services;

public sealed class SalesAccessTests
{
    [Fact]
    public void ReadOnlyRegistersRequireSalesView()
    {
        var type = typeof(AdminSalesController);
        Assert.Equal(PermissionCatalog.Sales.View, Assert.Single(type.GetCustomAttribute<RequirePermissionAttribute>()!.Permissions));
        foreach (var action in new[] { nameof(AdminSalesController.Index), nameof(AdminSalesController.Invoices),
                     nameof(AdminSalesController.Document), nameof(AdminSalesController.IssuedInvoice),
                     nameof(AdminSalesController.Proformas), nameof(AdminSalesController.SalesReports) })
            Assert.Null(type.GetMethod(action)!.GetCustomAttribute<RequirePermissionAttribute>());
    }

    [Theory]
    [InlineData(nameof(AdminSalesController.ExternalAdvanceFile), PermissionCatalog.Sales.Print)]
    [InlineData(nameof(AdminSalesController.CancellationProtocol), PermissionCatalog.Sales.Print)]
    [InlineData(nameof(AdminSalesController.Prepare), PermissionCatalog.Sales.Handover)]
    [InlineData(nameof(AdminSalesController.IssueHandover), PermissionCatalog.Sales.Handover)]
    [InlineData(nameof(AdminSalesController.PreviewCombinedInvoice), PermissionCatalog.Sales.Issue)]
    [InlineData(nameof(AdminSalesController.IssueCombinedInvoice), PermissionCatalog.Sales.Issue)]
    [InlineData(nameof(AdminSalesController.IssueInvoice), PermissionCatalog.Sales.Issue)]
    [InlineData(nameof(AdminSalesController.IssueAdvance), PermissionCatalog.Sales.Issue)]
    [InlineData(nameof(AdminSalesController.IssueStandalone), PermissionCatalog.Sales.Issue)]
    [InlineData(nameof(AdminSalesController.IssueProforma), PermissionCatalog.Sales.Issue)]
    [InlineData(nameof(AdminSalesController.RegisterExternalSale), PermissionCatalog.Sales.Issue)]
    [InlineData(nameof(AdminSalesController.RegisterExternalAdvance), PermissionCatalog.Sales.Issue)]
    [InlineData(nameof(AdminSalesController.RegisterExternalCreditNote), PermissionCatalog.Sales.Correct)]
    [InlineData(nameof(AdminSalesController.IssueDebitNote), PermissionCatalog.Sales.Correct)]
    [InlineData(nameof(AdminSalesController.CreditFromInvoice), PermissionCatalog.Sales.Correct)]
    [InlineData(nameof(AdminSalesController.CancelInvoice), PermissionCatalog.Sales.Cancel)]
    [InlineData(nameof(AdminSalesController.CancelPreview), PermissionCatalog.Sales.Cancel)]
    [InlineData(nameof(AdminSalesController.CancelConfirm), PermissionCatalog.Sales.Cancel)]
    [InlineData(nameof(AdminSalesController.CloseSalesReport), PermissionCatalog.Sales.Report)]
    [InlineData(nameof(AdminSalesController.CombinedPayment), PermissionCatalog.Payments.Record)]
    public void ActionsHaveIndependentGrants(string action, string expected)
    {
        var attribute = typeof(AdminSalesController).GetMethod(action)!.GetCustomAttribute<RequirePermissionAttribute>();
        Assert.Equal(expected, Assert.Single(Assert.IsType<RequirePermissionAttribute>(attribute).Permissions));
    }

    [Fact]
    public void CreatingAnOrderFromAProformaAlsoRequiresPartnerAccess()
    {
        var method = typeof(AdminSalesController).GetMethod(nameof(AdminSalesController.CreateProformaOrder))!;
        var attribute = Assert.IsType<RequirePermissionAttribute>(method.GetCustomAttribute<RequirePermissionAttribute>());
        Assert.Equal(new[] { PermissionCatalog.Orders.Create, PermissionCatalog.Partners.View }, attribute.Permissions);
    }

    [Fact]
    public void SalePrivilegesDependOnTheSubmittedOperations()
    {
        var handover = new SaleInput { OrderN = 22 };
        Assert.Equal(PermissionCatalog.Sales.Handover, Assert.Single(WarehousePostingService.SalePermissions(handover)));
        handover.IssueInvoice = true;
        Assert.Equal(new[] { PermissionCatalog.Sales.Handover, PermissionCatalog.Sales.Issue },
            WarehousePostingService.SalePermissions(handover));

        var direct = new SaleInput { Payment = "none" };
        Assert.Equal(new[] { PermissionCatalog.Sales.Handover, PermissionCatalog.Orders.Create },
            WarehousePostingService.SalePermissions(direct));
        direct.Payment = "full";
        direct.IssueInvoice = true;
        Assert.Equal(new[] { PermissionCatalog.Sales.Handover, PermissionCatalog.Orders.Create,
            PermissionCatalog.Sales.Issue, PermissionCatalog.Payments.Record }, WarehousePostingService.SalePermissions(direct));

        var credit = new SaleInput { SourceDocumentN = 9, IssueCreditNote = true };
        Assert.Equal(PermissionCatalog.Sales.Correct, Assert.Single(WarehousePostingService.SalePermissions(credit)));
    }

    [Theory]
    [InlineData(false, false, false, false)]
    [InlineData(true, false, false, false)]
    [InlineData(true, true, false, false)]
    [InlineData(true, false, true, false)]
    [InlineData(true, false, true, true)]
    [InlineData(true, true, true, true)]
    public void RegisterFiltersBeforeCountingAndMatchesIndividualDocumentAccess(bool sales, bool stock, bool deliveries, bool purchase)
    {
        var access = new WarehousePermissions { Sales = sales, Stock = stock, Deliveries = deliveries, Purchase = purchase };
        var documents = (from type in new[] { DocumentType.Receipt, DocumentType.Credit, DocumentType.Transfer,
                         DocumentType.Production, DocumentType.Scrap, DocumentType.Inventory, DocumentType.Opening }
                         from direction in Enum.GetValues<DocumentDirection>()
                         where DocumentType.SupportsDirection(type, direction)
                         select new Document { Direction = direction, DocumentTypeN = type }).ToArray();
        Assert.Equal(documents.Where(d => access.CanOpen(d.DocumentTypeN, d.Direction)).ToArray(),
            SalesQueries.VisibleDocuments(documents.AsQueryable(), access).ToArray());
        using var db = new ShopDbContext(new DbContextOptionsBuilder<ShopDbContext>().UseSqlServer().Options);
        Assert.Contains("SELECT", SalesQueries.VisibleDocuments(db.ActiveDocuments, access).ToQueryString());
    }
}
