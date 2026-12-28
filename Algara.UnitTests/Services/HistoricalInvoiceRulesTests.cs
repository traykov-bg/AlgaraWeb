using System.Reflection;
using Algara.Data.Models;
using Algara.Identity.Authorization;
using Algara.Web.Authorization;
using Algara.Web.Controllers;
using Microsoft.AspNetCore.Mvc;
using Algara.Web.Services.Warehouse;
using Algara.Web.ViewModels.Admin;

namespace Algara.UnitTests.Services;

public sealed class HistoricalInvoiceRulesTests
{
    private static readonly DateOnly Handover = new(2026, 11, 7);
    private static readonly DateOnly November = new(2026, 11, 1);
    private static readonly DateOnly December = new(2026, 12, 1);
    private static readonly DateOnly Today = new(2026, 12, 28);

    private static HistoricalEvidence OrderOne() => new(new HistoricalInvoicePage
    {
        HandoverOn = Handover, DeliveredOn = Handover, Today = Today, Sale = 650m, Paid = 650m,
        Payments = [new(1, new(2026, 11, 21), 650m, "В брой", PaymentEntryKind.Receipt)],
        Draft = new()
        {
            CompanyN = 9, Issuer = new("Издател", "ЕИК", "123", "BG123", "Пловдив", "ул. Люлякова 3"),
            RecipientN = 8, BillingPartnerN = 8, Recipient = new("Получател", "ЕИК", "456", null, "София", "ул. Рила 3"),
            Methods = [new(1, "В брой")], InvoiceDate = Today, LastNumber = 100, Store = "Магазин",
            Receipt = new(14, 1, "14", Today.AddDays(-1), 0), CreditNumbers = [],
            Totals = InvoiceDraftTotals.Calculate([new DocumentItem
            {
                N = 7, ProductN = 50, Name = "Маса", Unit = "бр.", Quantity = -1, IsCatalogueIssue = true,
                UnitPrice = 650m, UnitPriceIncludesVat = true, VatRate = 20
            }], [])
        }
    }, [November], "version");

    private static HistoricalInvoiceInput New => new()
    {
        Mode = "New", MethodN = 1, Proof = true, Terms = true, Note = "Сверено със счетоводството.",
        TaxDate = "2026-11-07", Period = "2026-12"
    };

    private static HistoricalInvoiceInput External => New with
    {
        Mode = "External", Number = "0000000412", InvoiceDate = "2026-11-12", Amount = "650,00",
        TaxDate = "2026-11-08", Period = "2026-11"
    };

    private static void Reject(HistoricalEvidence data, HistoricalInvoiceInput input)
    {
        var (decision, error) = HistoricalInvoiceRules.Check(data, input);
        Assert.Null(decision);
        Assert.False(string.IsNullOrWhiteSpace(error));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void PaidOrderOneKeepsActualReceiptDateAndBalanceAcrossBothChoices(bool external)
    {
        var data = OrderOne();
        var (result, error) = HistoricalInvoiceRules.Check(data, external ? External : New);
        Assert.Null(error);
        var decision = Assert.IsType<HistoricalDecision>(result);
        var sale = decision.Sale;
        Assert.Equal(1, sale.OrderN);
        Assert.Equal(650m, sale.Totals.Total);
        Assert.Equal(0m, sale.Totals.Total - Assert.Single(data.Page.Payments).Amount);
        Assert.Equal(data.Page.Draft.Receipt, sale.Receipt);
        Assert.Equal("В брой", sale.PaymentMethod);
        Assert.Equal(external ? Handover.AddDays(1) : Handover, sale.TaxDate);
        Assert.Equal(external ? November : December, decision.Period);
        Assert.Null(data.Page.Draft.HistoricalTaxDate);
        if (external)
        {
            var original = Assert.IsType<ExternalSaleInput>(decision.External);
            Assert.Equal("0000000412", original.Number);
            Assert.Equal(650m, original.Amount);
            Assert.Equal(new DateOnly(2026, 11, 12), original.Date);
            Assert.Equal(original.Date, sale.InvoiceDate);
            Assert.True(sale.InvoiceDate < sale.Receipt.DocumentDate);
        }
        else
        {
            Assert.Null(decision.External);
            Assert.Equal(Today, sale.InvoiceDate);
        }
    }

    [Fact]
    public void NewInvoiceRequiresOpenSelectedPeriodAndOpenMonthOfIssue()
    {
        var data = OrderOne();
        var prior = New with { Period = "2026-11" };
        Reject(data, prior);
        Reject(data with { Closed = [December] }, prior);
        Assert.NotNull(HistoricalInvoiceRules.Check(data with { Closed = [] }, prior).Decision);
        Assert.NotNull(HistoricalInvoiceRules.Check(data, New with { TaxDate = "2026-12-28" }).Decision);
    }

    [Theory]
    [InlineData(null, "2026-12")]
    [InlineData("07.11.2026", "2026-12")]
    [InlineData("2026-11-06", "2026-12")]
    [InlineData("2026-12-29", "2026-12")]
    [InlineData("2026-11-07", null)]
    [InlineData("2026-11-07", "2026-12-01")]
    [InlineData("2026-11-07", "2026-10")]
    [InlineData("2026-11-07", "2027-01")]
    public void DatesAndPeriodMustBeExplicitAndWithinTheReviewWindow(string? taxDate, string? period)
        => Reject(OrderOne(), New with { TaxDate = taxDate, Period = period });

    [Fact]
    public void ExternalOriginalNeedsExactAmountNumberAndIssueDateFromTaxDateThroughToday()
    {
        var data = OrderOne();
        Reject(data, External with { Amount = "650.01" });
        Reject(data, External with { Amount = null });
        Reject(data, External with { Number = "412" });
        Reject(data, External with { InvoiceDate = null });
        Reject(data, External with { InvoiceDate = "2026-11-07" });
        Reject(data, External with { InvoiceDate = "2026-12-29" });
        Assert.NotNull(HistoricalInvoiceRules.Check(data, External with { InvoiceDate = External.TaxDate }).Decision);
    }

    [Fact]
    public void NoImplicitChoiceOrExternalFieldsOnNewInvoice()
    {
        var data = OrderOne();
        Reject(data, New with { Mode = null });
        Reject(data, New with { Mode = "Unknown" });
        Reject(data, New with { Number = External.Number });
        Reject(data, New with { InvoiceDate = External.InvoiceDate });
        Reject(data, New with { Amount = External.Amount });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void BothChoicesRequireChecksActiveMethodReasonAndUnreportedSaleWithoutInvoice(bool external)
    {
        var data = OrderOne();
        var input = external ? External : New;
        Reject(data, input with { Proof = false });
        Reject(data, input with { Terms = false });
        Reject(data, input with { MethodN = 2 });
        Reject(data, input with { Note = " " });
        Reject(data, input with { Note = new string('а', 401) });
        Assert.NotNull(HistoricalInvoiceRules.Check(data, input with { Note = new string('а', 400) }).Decision);
        Reject(data with { Page = data.Page with { Problem = "Вече отчетена продажба." } }, input);
        Reject(data with { Page = data.Page with { Existing = new(17, "0000000017") } }, input);
    }

    [Theory]
    [InlineData(nameof(AdminSalesController.HistoricalInvoice), false)]
    [InlineData(nameof(AdminSalesController.PreviewHistoricalInvoice), true)]
    [InlineData(nameof(AdminSalesController.ConfirmHistoricalInvoice), true)]
    [InlineData(nameof(AdminSalesController.DeferHistoricalInvoice), true)]
    public void ReviewAndBothWritesRequireAccountingAndAllThreeAdditionalPermissions(string action, bool post)
    {
        var controller = typeof(AdminSalesController);
        var method = controller.GetMethod(action)!;
        Assert.Equal(OrderDocumentMode.Accounting, AdminSalesController.RequiredMode(action));
        Assert.Contains(PermissionCatalog.Sales.View, controller.GetCustomAttribute<RequirePermissionAttribute>()!.Permissions);
        Assert.Equal(new[] { PermissionCatalog.Sales.Issue, PermissionCatalog.Orders.View, PermissionCatalog.Payments.View },
            method.GetCustomAttribute<RequirePermissionAttribute>()!.Permissions);
        Assert.Equal(post, method.IsDefined(typeof(HttpPostAttribute)));
        Assert.Equal(post, method.IsDefined(typeof(ValidateAntiForgeryTokenAttribute)));
        Assert.Equal(!post, method.IsDefined(typeof(HttpGetAttribute)));
    }

    [Fact]
    public void TicketRequiresIdentityOfSaleRecipientAndUnchangedEvidence()
    {
        var data = OrderOne();
        var ticket = new HistoricalTicket(Guid.NewGuid(), "staff", 9, 14, 8, data.Version);
        Assert.True(data.Matches(ticket));
        Assert.False(data.Matches(ticket with { Id = Guid.Empty }));
        Assert.False(data.Matches(ticket with { CompanyN = 7 }));
        Assert.False(data.Matches(ticket with { ReceiptN = 1 }));
        Assert.False(data.Matches(ticket with { RecipientN = null }));
        Assert.False(data.Matches(ticket with { RecipientN = 6 }));
        Assert.False(data.Matches(ticket with { Version = "stale" }));
    }
}
