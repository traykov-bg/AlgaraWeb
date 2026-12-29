using System.Reflection;
using Algara.Data.Data;
using Algara.Data.Models;
using Algara.Identity.Authorization;
using Algara.Web.Authorization;
using Algara.Web.Controllers;
using Algara.Web.Services.Warehouse;
using Algara.Web.ViewModels.Admin;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.AspNetCore.Razor.TagHelpers;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using static Algara.Web.Services.Warehouse.OrderDocumentMode;

namespace Algara.UnitTests.Services;

public sealed class OrderDocumentModeTests
{
    [Fact]
    public void ExistingActivationsKeepBothOptionsAndExplicitFalseIsNotADefaultSentinel()
    {
        var activation = new WarehouseActivation();
        Assert.True(activation.StockDocumentsEnabled);
        Assert.True(activation.AccountingDocumentsEnabled);
        using var db = new ShopDbContext(new DbContextOptionsBuilder<ShopDbContext>()
            .UseSqlServer("Server=(local);Database=NeverOpenedOrderModes;Integrated Security=True").Options);
        var type = db.GetService<IDesignTimeModel>().Model.FindEntityType(typeof(WarehouseActivation))!;
        foreach (var name in new[] { nameof(activation.StockDocumentsEnabled), nameof(activation.AccountingDocumentsEnabled) })
        {
            var property = type.FindProperty(name)!;
            Assert.True(property.IsConcurrencyToken);
            Assert.Equal(true, property.GetDefaultValue());
            Assert.Equal(true, property.Sentinel);
        }
        Assert.Contains(type.GetCheckConstraints(), c => c.Name == "CK_WarehouseActivations_DocumentMode" &&
            c.Sql == "[AccountingDocumentsEnabled] = 0 OR [StockDocumentsEnabled] = 1");
    }

    [Fact]
    public void SavingIsRestrictedToSettingsManagersAndValidCompanyModes()
    {
        var controller = typeof(AdminOrderDocumentsController);
        Assert.Equal(PermissionCatalog.Settings.Manage,
            Assert.Single(controller.GetCustomAttribute<RequirePermissionAttribute>()!.Permissions));
        var saves = controller.GetMethods().Where(m => m.GetCustomAttribute<HttpPostAttribute>() != null).ToList();
        Assert.Contains(saves, m => m.Name == nameof(AdminOrderDocumentsController.Index));
        Assert.Contains(saves, m => m.Name == nameof(AdminOrderDocumentsController.Automation));
        Assert.All(saves, save => Assert.NotNull(save.GetCustomAttribute<ValidateAntiForgeryTokenAttribute>()));
        var form = new OrderDocumentSettings { OriginalMode = Accounting };
        Assert.False(form.Valid);
        form.CompanyN = 3;
        Assert.True(form.Valid);
        form.AccountingDocumentsEnabled = true;
        Assert.False(form.Valid);
        form.StockDocumentsEnabled = true;
        Assert.True(form.Valid);
        form.AccountingDocumentsEnabled = false;
        Assert.True(form.Valid);
        form.OriginalMode = (OrderDocumentMode)9;
        Assert.False(form.Valid);
    }

    [Theory]
    [InlineData(OrdersOnly, true, true, true)]
    [InlineData(Stock, true, true, true)]
    [InlineData(Accounting, true, true, false)]
    [InlineData(Accounting, true, false, false)]
    [InlineData(Stock, false, false, false)]
    [InlineData(OrdersOnly, false, true, false)]
    public void HandoverReviewIsSuggestedOnlyWhenEnablingAccounting(OrderDocumentMode before,
        bool stock, bool accounting, bool enabling)
    {
        var settings = new OrderDocumentSettings
        {
            CompanyN = 9, OriginalMode = before,
            StockDocumentsEnabled = stock, AccountingDocumentsEnabled = accounting
        };
        Assert.Equal(enabling, settings.EnablingAccounting);
        Assert.Null(settings.PendingHandovers);
        settings.PendingHandovers = 4;
        Assert.Equal(enabling, settings.EnablingAccounting);
    }

    [Fact]
    public void HandoverCountIsNeverAFormInputOrAConditionForSavingSettings()
    {
        var count = typeof(OrderDocumentSettings).GetProperty(nameof(OrderDocumentSettings.PendingHandovers))!;
        Assert.NotNull(count.GetCustomAttribute<BindNeverAttribute>());
        var settings = new OrderDocumentSettings
        {
            CompanyN = 7, OriginalMode = Stock, StockDocumentsEnabled = true, AccountingDocumentsEnabled = true
        };
        foreach (var pending in new int?[] { null, 0, 3 })
        {
            settings.PendingHandovers = pending;
            Assert.True(settings.Valid);
        }
    }

    [Theory]
    [InlineData(typeof(Document), PermissionCatalog.Sales.Handover, Stock)]
    [InlineData(typeof(Document), PermissionCatalog.Sales.Correct, Stock)]
    [InlineData(typeof(Document), PermissionCatalog.Sales.Cancel, Stock)]
    [InlineData(typeof(Invoice), PermissionCatalog.Sales.Correct, Accounting)]
    [InlineData(typeof(Invoice), PermissionCatalog.Sales.Issue, Accounting)]
    [InlineData(typeof(InvoiceCancellation), PermissionCatalog.Sales.Cancel, Accounting)]
    [InlineData(typeof(SalesReport), PermissionCatalog.Sales.Report, Accounting)]
    [InlineData(typeof(DepositReview), PermissionCatalog.Sales.Report, OrdersOnly)]
    [InlineData(typeof(WarehouseActivation), PermissionCatalog.Settings.Manage, OrdersOnly)]
    [InlineData(typeof(Invoice), PermissionCatalog.Suppliers.Invoices, OrdersOnly)]
    [InlineData(typeof(Invoice), PermissionCatalog.Suppliers.Correct, OrdersOnly)]
    [InlineData(typeof(Document), PermissionCatalog.Suppliers.Return, OrdersOnly)]
    [InlineData(typeof(Document), PermissionCatalog.Payments.Record, OrdersOnly)]
    public void SaveGateDistinguishesIncomingDocumentsAndNonPostingOperations(Type entity,
        string permission, OrderDocumentMode minimum)
    {
        Assert.Equal(minimum, OrderDocumentModes.RequiredForWrite(entity, [permission]));
        foreach (var mode in Enum.GetValues<OrderDocumentMode>())
            Assert.Equal(mode >= minimum, OrderDocumentModes.BlockReason(mode, minimum) == null);
    }

    [Fact]
    public void ReceiptWithInvoiceNeedsBothOptions()
    {
        var grant = WarehousePostingService.SalePermissions(new SaleInput { OrderN = 16, IssueInvoice = true });
        Assert.Equal(Accounting, OrderDocumentModes.RequiredForWrite(typeof(Document), grant));
    }

    [Theory]
    [InlineData("Prepare", Stock)]
    [InlineData("Issue", Stock)]
    [InlineData("IssueHandover", Stock)]
    [InlineData("Credit", Stock)]
    [InlineData("IssueInvoice", Accounting)]
    [InlineData("CloseSalesReport", Accounting)]
    [InlineData("RegisterExternalSale", Accounting)]
    [InlineData("CreditFromInvoice", Accounting)]
    [InlineData("IssueCombinedInvoice", Accounting)]
    [InlineData("IssueProforma", Accounting)]
    [InlineData("IssueCreditNote", Accounting)]
    [InlineData("IssueDebitNote", Accounting)]
    [InlineData("CombinedPayment", OrdersOnly)]
    [InlineData("Document", OrdersOnly)]
    [InlineData("SalesReport", OrdersOnly)]
    [InlineData("IssuedInvoice", OrdersOnly)]
    [InlineData("ExternalAdvanceFile", OrdersOnly)]
    [InlineData("CancellationProtocol", OrdersOnly)]
    [InlineData("CreateProformaOrder", OrdersOnly)]
    public void ReadAndPaymentRoutesRemainAvailable(string action, OrderDocumentMode minimum)
    {
        Assert.NotNull(typeof(AdminSalesController).GetMethod(action));
        Assert.Equal(minimum, AdminSalesController.RequiredMode(action));
    }

    [Theory]
    [InlineData("AdminSales", null, "Invoice", Stock, true)]
    [InlineData("AdminSales", null, "IssuedInvoice", OrdersOnly, false)]
    [InlineData("AdminSales", null, "Prepare", Stock, false)]
    [InlineData("AdminSales", "AdminSupplierInvoices", "Invoice", OrdersOnly, false)]
    [InlineData("AdminPayments", "AdminSales", "ExternalAdvance", Stock, true)]
    [InlineData("AdminPayments", "AdminSales", "ExternalAdvance", Accounting, false)]
    [InlineData("Admin", "AdminSales", "Prepare", OrdersOnly, true)]
    public async Task LinksRespectTheTargetController(string origin, string? target, string action,
        OrderDocumentMode mode, bool hidden)
    {
        var context = new ViewContext { HttpContext = new DefaultHttpContext(), RouteData = new Microsoft.AspNetCore.Routing.RouteData() };
        context.RouteData.Values["controller"] = origin;
        context.HttpContext.Items[typeof(OrderDocumentModes)] = mode;
        var attributes = new TagHelperAttributeList { { "asp-action", action } };
        if (target != null) attributes.Add("asp-controller", target);
        var output = new TagHelperOutput("a", new TagHelperAttributeList(),
            (_, _) => Task.FromResult<TagHelperContent>(new DefaultTagHelperContent()));
        await new OrderDocumentLinkTagHelper { ViewContext = context }.ProcessAsync(
            new TagHelperContext(attributes, new Dictionary<object, object>(), "example"), output);
        Assert.Equal(hidden, output.TagName == null);
    }
}
