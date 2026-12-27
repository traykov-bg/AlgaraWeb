using System.Reflection;
using Algara.Data.Data;
using Algara.Data.Models;
using Algara.Identity.Authorization;
using Algara.Web.Authorization;
using Algara.Web.Controllers;
using Algara.Web.Services;
using Algara.Web.Services.Payments;
using Algara.Web.ViewModels.Admin;
using Microsoft.EntityFrameworkCore;

namespace Algara.UnitTests.Services;

public sealed class PaymentRegisterTests
{
    [Theory]
    [InlineData(0, 60, "Partial", "Остатък", 40)]
    [InlineData(25, 75, "Paid", "Платена", null)]
    [InlineData(25, 100, "Overpaid", "За връщане", 25)]
    [InlineData(100, 100, "Overpaid", "За връщане", 100)]
    [InlineData(100, 0, "Paid", "Платена", null)]
    public void CreditReducesAmountDueWithoutChangingPaymentHistory(int credit, int paid, string state, string label, int? due)
    {
        var order = new Order { TotalAmount = 100, CreditedAmount = credit, Status = OrderStatus.Delivered };
        Assert.Equal(100m - credit, order.AmountDue);
        Assert.Equal(state, PaymentRules.State(order, paid, new DateOnly(2026, 12, 21)));
        Assert.Equal((label, (decimal?)due), AdminOrderRead.Balance(order, paid, true));
        Assert.Equal(100m, order.TotalAmount);
    }

    [Theory]
    [InlineData(0, 200, "Partial", "Остатък", 60)]
    [InlineData(0, 225, "Partial", "Остатък", 35)]
    [InlineData(0, 260, "Paid", "Платена", null)]
    [InlineData(230, 260, "Overpaid", "За връщане", 230)]
    [InlineData(230, 30, "Paid", "Платена", null)]
    public void DebitAndReturnKeepTheAdditionalServiceSeparate(int credit, int paid, string state, string label, int? due)
    {
        var day = new DateOnly(2026, 12, 26);
        var order = new Order { TotalAmount = 200, DebitedAmount = 60, CreditedAmount = credit, Status = OrderStatus.Delivered };
        Assert.Equal(260m - credit, order.AmountDue);
        Assert.Equal(state, PaymentRules.State(order, paid, day));
        Assert.Equal((label, (decimal?)due), AdminOrderRead.Balance(order, paid, true));
        Assert.Equal(200m, order.TotalAmount);
        Assert.Empty(order.Payments);
    }

    [Fact]
    public void OutstandingDebitCountsForOverdueAndDeliveryWarnings()
    {
        var day = new DateOnly(2026, 12, 26);
        var order = new Order { Status = OrderStatus.Shipped, TotalAmount = 200, DebitedAmount = 60, PaymentDueOn = day };
        Assert.Equal("Overdue", PaymentRules.State(order, 200, day.AddDays(1)));
        Assert.NotNull(OrderStatusPaymentNotice.Create(order, OrderStatus.Delivered, 200, false, 0, false));
        Assert.Null(OrderStatusPaymentNotice.Create(order, OrderStatus.Delivered, 260, false, 0, false));
    }

    [Fact]
    public void PaymentNoticeUsesActualBalanceAtDelivery()
    {
        var order = new Order { TotalAmount = 100, CreditedAmount = 10, Status = OrderStatus.Shipped };
        Assert.Null(OrderStatusPaymentNotice.Create(order, OrderStatus.Delivered, 90, false, 0, false));
        Assert.NotNull(OrderStatusPaymentNotice.Create(order, OrderStatus.Delivered, 89.99m, false, 0, false));
    }

    [Fact]
    public void SignedTotalsIncludeReversalsAndExcludeInternalAllocationsEvenOnOneSide()
    {
        var rows = new List<PaymentRegisterRow>
        {
            new() { Kind = PaymentRegisterKind.Supplier, Amount = -35m },
            new() { Kind = PaymentRegisterKind.Receipt, Amount = 80m },
            new() { Kind = PaymentRegisterKind.Receipt, Amount = 20m },
            new() { Kind = PaymentRegisterKind.Refund, Amount = -25m },
            new() { Kind = PaymentRegisterKind.Correction, Amount = -5m },
            new() { Kind = PaymentRegisterKind.Correction, Amount = 5m },
            new() { Kind = PaymentRegisterKind.Allocation, Amount = 50m }
        }.AsQueryable();
        var totals = new PaymentRegisterTotals(PaymentRegisterQuery.Subtotals(rows).ToList());
        Assert.Equal(75m, totals.Customer);
        Assert.Equal(-35m, totals.Supplier);
        Assert.Equal(40m, totals.Net);
        Assert.Equal(7, totals.Count);
        Assert.Equal(1, totals.Transfers);
    }

    [Fact]
    public void MatchingPaymentIdsAndNumbersStayDistinctAcrossSourcesAndPages()
    {
        var day = new DateOnly(2026, 12, 21);
        var receipt = new PaymentRegisterRow { N = 5, Kind = PaymentRegisterKind.Receipt, Number = "001", OrderN = 9,
            DocumentN = 11, Party = "Иван", PartnerN = 12, MethodN = 1, PaidOn = day, HasAttachment = true };
        var supplier = new PaymentRegisterRow { N = 5, Kind = PaymentRegisterKind.Supplier, Number = "001",
            DocumentN = 21, Party = "Линия", PartnerN = 13, MethodN = 2, PaidOn = day };
        var rows = new[] { supplier, receipt }.AsQueryable();
        var numbered = PaymentRegisterQuery.Filter(rows, new() { Search = "001" });
        Assert.Same(receipt, Assert.Single(PaymentRegisterQuery.Page(numbered, 1, 1)));
        Assert.Same(supplier, Assert.Single(PaymentRegisterQuery.Page(numbered, 2, 1)));
        Assert.Same(receipt, Assert.Single(PaymentRegisterQuery.Filter(rows, new() { Search = "№9", OrderN = 9 })));
        Assert.Same(supplier, Assert.Single(PaymentRegisterQuery.Filter(rows, new() { Search = "ини", Kind = PaymentRegisterKind.Supplier,
            PartnerN = 13, DocumentN = 21, From = day, To = day, MethodN = 2 })));
        Assert.Empty(PaymentRegisterQuery.Filter(rows, new() { DocumentN = 21, OrderN = 9 }));
        Assert.Empty(PaymentRegisterQuery.Filter(rows, new() { To = day.AddDays(-1) }));
    }

    [Fact]
    public void CommonRegisterRequiresBothSourcesPermissions()
    {
        var controller = typeof(AdminPaymentsController);
        var keys = controller.GetCustomAttributes<RequirePermissionAttribute>()
            .Concat(controller.GetMethod(nameof(AdminPaymentsController.Register))!.GetCustomAttributes<RequirePermissionAttribute>())
            .SelectMany(a => a.Permissions).ToArray();
        Assert.Contains(PermissionCatalog.Payments.View, keys);
        Assert.Contains(PermissionCatalog.Orders.View, keys);
        Assert.Contains(PermissionCatalog.Settings.Manage, keys);
        Assert.Contains(PermissionCatalog.Partners.View, keys);
    }

    [Fact]
    public void SqlServerCombinesBothLedgersBeforeSummingAndPagingWithoutLoadingFiles()
    {
        using var db = new ShopDbContext(new DbContextOptionsBuilder<ShopDbContext>().UseSqlServer().Options);
        var rows = PaymentRegisterQuery.Filter(PaymentRegisterQuery.Rows(db, 3),
            new() { From = new DateOnly(2026, 1, 1), Search = "27", MethodN = 2, PartnerN = 9 });
        var sql = PaymentRegisterQuery.Page(rows, 1, 10).ToQueryString();
        Assert.Contains("UNION ALL", sql);
        Assert.Contains("LEFT JOIN", sql);
        Assert.Contains("[SupplierPayments]", sql);
        Assert.Contains("[OrderPayments]", sql);
        Assert.Contains("[OrderPaymentDocuments]", sql);
        Assert.DoesNotContain("[Contents]", sql);
        Assert.Contains("OFFSET", sql);
        var totals = PaymentRegisterQuery.Subtotals(rows).ToQueryString();
        Assert.Contains("UNION ALL", totals);
        Assert.Contains("GROUP BY", totals);
        Assert.Contains("SUM(", totals);
        var noCompany = PaymentRegisterQuery.Rows(db, null).ToQueryString();
        Assert.DoesNotContain("[SupplierPayments]", noCompany);
        Assert.Contains("[IsCancelled]", noCompany);
    }
}
