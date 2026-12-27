using System.Reflection;
using Algara.Data.Data;
using Algara.Data.Models;
using Algara.Identity.Authorization;
using Algara.Web.Authorization;
using Algara.Web.Controllers;
using Algara.Web.Services.Payments;
using Algara.Web.Services.Warehouse;
using Algara.Web.ViewModels.Admin;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Algara.UnitTests.Services;

public sealed class SupplierSettlementTests
{
    [Theory]
    [InlineData("№ S-75")]
    [InlineData("#S-75")]
    [InlineData("S-75")]
    public void SupplierRefundCanBeFoundByDisplayedDeliveryNumber(string search)
    {
        var rows = new[]
        {
            new PaymentRegisterRow { Number = "S-75", Amount = 86m, Kind = PaymentRegisterKind.SupplierRefund },
            new PaymentRegisterRow { Number = "S-75", Amount = -360m, Kind = PaymentRegisterKind.Supplier },
            new PaymentRegisterRow { Number = "S-76", Amount = 50m, Kind = PaymentRegisterKind.SupplierRefund }
        }.AsQueryable();
        var match = Assert.Single(PaymentRegisterQuery.Filter(rows, new() { Search = search, Kind = PaymentRegisterKind.SupplierRefund }));
        Assert.Equal(86m, match.Amount);
    }

    private static readonly DateOnly Today = new(2026, 12, 27);

    private static SupplierSettlementPage Page(bool offset)
    {
        var input = new SupplierSettlementInput
        {
            SubmissionId = Guid.NewGuid(), CompanyN = 9, DeliveryN = 52, Amount = offset ? 84m : 100m, PaidOn = Today,
            Offset = offset, Target = offset ? "D:51" : null, MethodN = offset ? null : 3
        };
        return new()
        {
            Today = Today, Input = input,
            Source = new()
            {
                N = 52, Total = 360, Adjustment = -270, Paid = 360, SupplierCompanyN = 12, DocumentDate = Today.AddDays(-12)
            },
            Targets = offset ? [Target()] : [], Methods = offset ? [] : [new(3, "Банка")]
        };
    }

    private static WarehouseBill Target(int id = 51, int supplier = 12, decimal paid = 0, bool expense = false) =>
        new() { N = id, IsExpense = expense, Total = 84, Paid = paid, SupplierCompanyN = supplier, DocumentDate = Today.AddDays(-3) };

    [Theory]
    [InlineData(true, "0.01", true)]
    [InlineData(true, "84", true)]
    [InlineData(true, "84.01", false)]
    [InlineData(false, "270", true)]
    [InlineData(false, "270.01", false)]
    [InlineData(false, "0.001", false)]
    [InlineData(false, "-1", false)]
    [InlineData(false, "0", false)]
    public void SettlementLimitedByEachBalance(bool offset, string amount, bool allowed)
    {
        var page = Page(offset);
        page.Input.Amount = decimal.Parse(amount, System.Globalization.CultureInfo.InvariantCulture);
        Assert.Equal(allowed, SupplierSettlementQueries.Validate(page) == null);
        Assert.Equal(-270m, page.Source.Balance);
        Assert.Equal(offset ? 84m : 270m, page.Limit);
    }

    [Fact]
    public void CashAndOffsetCannotBeMixedOrMovedToAnUnrelatedSupplier()
    {
        var page = Page(true);
        page.Input.MethodN = 3;
        Assert.NotNull(SupplierSettlementQueries.Validate(page));
        page.Input.MethodN = null;
        page.Targets = [Target(supplier: 13)];
        Assert.NotNull(SupplierSettlementQueries.Validate(page));
        page.Targets = [Target(paid: 84)];
        Assert.NotNull(SupplierSettlementQueries.Validate(page));
        page.Input.Target = "D:52";
        page.Targets = [Target(id: 52)];
        Assert.NotNull(SupplierSettlementQueries.Validate(page));
        page.Input.Target = "I:52";
        page.Targets = [Target(id: 52, expense: true)];
        Assert.Null(SupplierSettlementQueries.Validate(page));
        page.Input.InvoiceN = 52;
        Assert.NotNull(SupplierSettlementQueries.Validate(page));
        var refund = Page(false);
        refund.Input.Target = "D:51";
        Assert.NotNull(SupplierSettlementQueries.Validate(refund));
        refund.Input.Target = null;
        refund.Methods.Clear();
        Assert.NotNull(SupplierSettlementQueries.Validate(refund));
    }

    [Theory]
    [InlineData(-13, false, false)]
    [InlineData(-12, false, true)]
    [InlineData(-4, true, false)]
    [InlineData(-3, true, true)]
    [InlineData(0, true, true)]
    [InlineData(1, false, false)]
    public void DateCheckedAgainstBothDocumentsAndToday(int days, bool offset, bool valid)
    {
        var page = Page(offset);
        page.Input.PaidOn = Today.AddDays(days);
        Assert.Equal(valid, SupplierSettlementQueries.Validate(page) == null);
    }

    [Fact]
    public void ReturnDoesNotCreateAnEarlierClaimEvenWhenDeliveryWasAlreadyPaid()
    {
        Assert.Equal(0m, SupplierSettlementQueries.AvailableSince(-270m, true, [new(Today, -270m)]));
        Assert.Equal(270m, SupplierSettlementQueries.AvailableSince(-270m, true, []));
        // A later payment can also be the event that turns a debt into a claim.
        Assert.Equal(0m, SupplierSettlementQueries.AvailableSince(-10m, true, [new(Today, -30m)]));
    }

    [Fact]
    public void OlderClaimIsLimitedByTheLowestInterveningBalance()
    {
        // A 100.01 claim was reduced by a refund or offset of 70, then another
        // return of 90 increased it to 120.01. Both endpoint balances exceed 30.01.
        var available = SupplierSettlementQueries.AvailableSince(-120.01m, true,
            [new(Today.AddDays(-2), 70m), new(Today, -90m)]);
        Assert.Equal(30.01m, available);
        Assert.Equal(0m, SupplierSettlementQueries.AvailableSince(-120.01m, true,
            [new(Today, -120.01m), new(Today.AddDays(-2), 100.01m)]));
    }

    [Fact]
    public void OffsetCannotSpendALaterDebitOrReuseAnAlreadyPaidAmount()
    {
        // A payment reduced 84.00 to one cent before a debit raised it to 84.00 again.
        var available = SupplierSettlementQueries.AvailableSince(84m, false,
            [new(Today, 83.99m), new(Today.AddDays(-1), -83.99m)]);
        Assert.Equal(.01m, available);
        Assert.Equal(0m, SupplierSettlementQueries.AvailableSince(84m, false, [new(Today, 85m)]));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void LaterActivityDoesNotBlockValidEarlierAmounts(bool receivable)
    {
        var sign = receivable ? -1m : 1m;
        var limit = SupplierSettlementQueries.AvailableSince(12.34m * sign, receivable,
            [new(Today.AddDays(-2), -15m * sign), new(Today.AddDays(-1), 0m), new(Today, -8m * sign)]);
        Assert.Equal(12.34m, limit);
    }

    [Fact]
    public void ChangeOfHistoricalLimitRequiresAnotherPreviewEvenIfCurrentBalancesMatch()
    {
        var page = Page(true);
        page.Input.PaidOn = Today.AddDays(-2);
        page.Input.Amount = 6m;
        page.HistoricalLimit = 12m;
        var preview = SupplierSettlementQueries.Fingerprint(page);
        page.HistoricalLimit = 6m;
        Assert.NotEqual(preview, SupplierSettlementQueries.Fingerprint(page));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void DailyChangesUseJustTheSelectedLedgerAndExcludeLinkedNotes(bool expense)
    {
        using var db = new ShopDbContext(new DbContextOptionsBuilder<ShopDbContext>().UseSqlServer().Options);
        var sql = SupplierBalances.ChangesAfter(db, expense, 52, Today.AddDays(-3)).ToQueryString();
        Assert.Contains("GROUP BY", sql);
        Assert.Contains("SUM(", sql);
        Assert.Contains("[SupplierPayments]", sql);
        Assert.Contains("[PaidOn]", sql);
        Assert.Contains("[InvoiceDate]", sql);
        Assert.Contains("[ReturnDocumentN] IS NULL", sql);
        Assert.Contains("[SupplierOffsets]", sql);
        Assert.Equal(expense, sql.Contains("[TargetInvoiceN]"));
        Assert.Equal(!expense, sql.Contains("[TargetDocumentN]"));
        Assert.Equal(!expense, sql.Contains("[DocumentDate]"));
        Assert.DoesNotContain("[Contents]", sql);
        var current = expense ? SupplierBalances.ExpenseAdjustments(db).ToQueryString()
            : SupplierBalances.DeliveryAdjustments(db).ToQueryString();
        Assert.DoesNotContain("[PaidOn]", current);
        Assert.DoesNotContain("[InvoiceDate]", current);
        Assert.DoesNotContain("[DocumentDate]", current);
    }

    [Fact]
    public void FingerprintCoversBalancesAndChosenMethodButIgnoresUnrelatedDocuments()
    {
        var offset = Page(true);
        var original = SupplierSettlementQueries.Fingerprint(offset);
        offset.Targets.Add(Target(48));
        Assert.Equal(original, SupplierSettlementQueries.Fingerprint(offset));
        offset.Targets[0] = Target(paid: 1);
        Assert.NotEqual(original, SupplierSettlementQueries.Fingerprint(offset));
        var refund = Page(false);
        original = SupplierSettlementQueries.Fingerprint(refund);
        refund.Methods[0] = new(3, "Друг начин");
        Assert.NotEqual(original, SupplierSettlementQueries.Fingerprint(refund));
    }

    [Fact]
    public void NegativePaymentRestoresBalanceAndCountsAsIncomingSupplierCashOnly()
    {
        var page = new WarehouseDocumentPage
        {
            Document = new()
            {
                TotalAmount = 360m, Items = [new() { N = 9, Quantity = 4 }],
                SupplierPayments = [new() { Amount = 360m }, new() { Amount = -100m }]
            },
            InvoicedUnits = new() { [9] = 2 }, ReturnedUnbilled = new() { [9] = 2 }, ReturnedUnbilledAmount = 180m,
            SupplierDocuments = [new(1, InvoiceType.Sale, "1", false, Today, 180m), new(2, InvoiceType.Credit, "2", false, Today, -90m, 34)],
            Adjustment = -270m + 84m
        };
        Assert.Equal(-86m, page.Balance);
        Assert.Equal(0m, page.RemainingAmount);
        Assert.Equal(0, page.RemainingUnits);
        var rows = new[]
        {
            new PaymentRegisterRow { Kind = PaymentRegisterKind.Supplier, Amount = -360m },
            new PaymentRegisterRow { Kind = PaymentRegisterKind.SupplierRefund, Amount = 100m }
        }.AsQueryable();
        var totals = new PaymentRegisterTotals(PaymentRegisterQuery.Subtotals(rows).ToList());
        Assert.Equal(-260m, totals.Supplier);
        Assert.Equal(0m, totals.Customer);
        Assert.Equal(-260m, totals.Net);
        Assert.Equal(100m, Assert.Single(PaymentRegisterQuery.Filter(rows, new() { Kind = PaymentRegisterKind.SupplierRefund })).Amount);
    }

    [Fact]
    public void SettlementSourceAndTargetsTranslateWithoutLoadingAttachments()
    {
        using var db = new ShopDbContext(new DbContextOptionsBuilder<ShopDbContext>().UseSqlServer().Options);
        var bills = new WarehouseQueries(db, TimeProvider.System).SupplierBills(new()
        {
            CompanyN = 9, Filter = new() { Tab = "debts" }
        });
        var targets = bills.Where(b => b.SupplierCompanyN == 12 && b.Paid < b.Total + b.Adjustment && (b.N != 52 || b.IsExpense))
            .OrderBy(b => b.DueOn).ThenBy(b => b.DocumentDate).ThenBy(b => b.IsExpense).ThenBy(b => b.N);
        var sql = targets.ToQueryString();
        Assert.Contains("[SupplierOffsets]", sql);
        Assert.Contains("[TargetInvoiceN]", sql);
        Assert.Contains("[TargetDocumentN]", sql);
        Assert.Contains("[ReturnDocumentN]", sql);
        Assert.Contains("CONVERT(decimal(18,2)", sql.Replace(" ", ""), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("[Contents]", sql);
        var register = PaymentRegisterQuery.Rows(db, 9, true, true).ToQueryString();
        Assert.DoesNotContain("[SupplierOffsets]", register);
    }

    [Theory]
    [InlineData(nameof(AdminSupplierSettlementsController.Create))]
    [InlineData(nameof(AdminSupplierSettlementsController.Preview))]
    [InlineData(nameof(AdminSupplierSettlementsController.Edit))]
    [InlineData(nameof(AdminSupplierSettlementsController.Save))]
    public void SettlementRequiresExplicitGrantAndPaymentAndPriceAccess(string action)
    {
        var type = typeof(AdminSupplierSettlementsController);
        var method = type.GetMethod(action)!;
        Assert.Contains(PermissionCatalog.Suppliers.Settle, method.GetCustomAttributes<RequirePermissionAttribute>().SelectMany(a => a.Permissions));
        Assert.Contains(PermissionCatalog.Prices.Purchase, type.GetCustomAttributes<RequirePermissionAttribute>().SelectMany(a => a.Permissions));
        Assert.Contains(PermissionCatalog.Payments.View, type.GetCustomAttributes<RequirePermissionAttribute>().SelectMany(a => a.Permissions));
        if (action != nameof(AdminSupplierSettlementsController.Create))
            Assert.NotNull(method.GetCustomAttribute<ValidateAntiForgeryTokenAttribute>());
    }
}
