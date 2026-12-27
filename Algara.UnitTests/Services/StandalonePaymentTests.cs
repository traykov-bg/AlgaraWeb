using System.Reflection;
using Algara.Data.Data;
using Algara.Data.Models;
using Algara.Identity.Authorization;
using Algara.Web.Authorization;
using Algara.Web.Controllers;
using Algara.Web.Services.Payments;
using Algara.Web.ViewModels.Admin;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Algara.UnitTests.Services;

public sealed class StandalonePaymentTests
{
    private static readonly DateOnly Day = new(2026, 12, 26);

    private static StandalonePaymentRow Bill() =>
        new(45, 9, "0000000105", Day, Day.AddDays(14), 420m, 1, "Банка", "{}");

    private static StandalonePayment Entry() => new()
    {
        N = 15, InvoiceN = 45, Amount = 120m, PaidOn = Day, MethodN = 2,
        Location = "Магазин", MethodName = "Карта", Note = "ПОС",
        StandaloneInvoice = new() { InvoiceN = 45, Invoice = new() { Number = "0000000105" } }
    };

    [Fact]
    public void FullAndPartialPaymentsAreLimitedByInvoiceBalanceRegardlessOfDelivery()
    {
        var row = Bill();
        var input = new StandalonePaymentInput(120m, 2, Day, "Магазин", "ПОС");
        Assert.Null(input.Error(row, Day));
        row.History = [Entry()];
        Assert.Equal(300m, row.Due);
        Assert.Null((input with { Amount = 300m }).Error(row, Day));
        foreach (var invalid in new[] { -1m, 0m, 0.001m, 300.01m })
            Assert.NotNull((input with { Amount = invalid }).Error(row, Day));
        row.History = [Entry(), new() { Amount = 300m }];
        Assert.Equal(0m, row.Due);
        Assert.NotNull(input.Error(row, Day));
    }

    [Fact]
    public void DebitReopensThePaidInvoiceAndLimitsInstallmentsToTheNewBalance()
    {
        var paid = Bill() with { History = [Entry(), new() { Amount = 300m }] };
        var row = paid with { DebitedAmount = 60m };
        Assert.NotEqual(paid.Fingerprint([]), row.Fingerprint([]));
        Assert.Equal(420m, row.Total);
        Assert.Equal(420m, row.Paid);
        Assert.Equal(480m, row.AdjustedTotal);
        Assert.Equal(60m, row.Due);
        var input = new StandalonePaymentInput(25m, 2, Day, "Магазин", null);
        Assert.Null(input.Error(row, Day));
        row.History = [.. row.History, new() { Amount = input.Amount }];
        Assert.Equal(35m, row.Due);
        Assert.Null((input with { Amount = 35m }).Error(row, Day));
        Assert.NotNull((input with { Amount = 35.01m }).Error(row, Day));
    }

    [Fact]
    public void PaymentDatesAndPlaceAreCheckedBeforeWriting()
    {
        var input = new StandalonePaymentInput(1m, 2, Day, "Банка", null);
        Assert.NotNull((input with { PaidOn = Day.AddDays(-1) }).Error(Bill(), Day));
        Assert.NotNull((input with { PaidOn = Day.AddDays(1) }).Error(Bill(), Day));
        Assert.Null((input with { PaidOn = Day.AddDays(1) }).Error(Bill(), Day.AddDays(2)));
        Assert.NotNull((input with { Location = " " }).Error(Bill(), Day));
        Assert.NotNull((input with { Location = new string('a', 201) }).Error(Bill(), Day));
        Assert.NotNull((input with { Note = new string('a', 1001) }).Error(Bill(), Day));
    }

    [Fact]
    public void SameTicketMustNotRecordNewPaymentTerms()
    {
        var saved = Entry();
        var input = new StandalonePaymentInput(120m, 2, Day, "Магазин", "ПОС");
        Assert.True(input.Matches(saved));
        Assert.False((input with { MethodN = 1 }).Matches(saved));
        Assert.False((input with { PaidOn = Day.AddDays(1) }).Matches(saved));
        Assert.False((input with { Location = "Цех" }).Matches(saved));
        Assert.False((input with { Amount = 120.01m }).Matches(saved));
        Assert.False((input with { Note = null }).Matches(saved));
    }

    [Fact]
    public void InvoiceReceiptAndPaymentMethodChangesInvalidateStalePaymentForms()
    {
        var row = Bill();
        PaymentMethod[] methods = [new() { N = 1, Name = "Банка" }];
        var version = row.Fingerprint(methods);
        Assert.Equal(version, Bill().Fingerprint(methods));
        Assert.NotEqual(version, row.Fingerprint([]));
        Assert.NotEqual(version, (row with { Number = "0000000106" }).Fingerprint(methods));
        Assert.NotEqual(version, (row with { PartnerSnapshot = "{\"Name\":\"Друг\"}" }).Fingerprint(methods));
        row.History = [Entry()];
        Assert.NotEqual(version, row.Fingerprint(methods));
    }

    [Fact]
    public void SameLedgerIdsOnOrdersAndInvoicesAreSeparateMovements()
    {
        var orders = new[] { new OrderPayment { N = 15, OrderN = 105, PaidOn = Day, Amount = 40m, MethodN = 1 } }.AsQueryable();
        var invoices = new[] { Entry() }.AsQueryable();
        var rows = PaymentMovements.Rows(PaymentMovements.Filter(orders, new(), invoices)).ToList();
        Assert.Equal(2, rows.Count);
        Assert.Equal(160m, PaymentMovementTotals.FromRows(rows).Net);
        Assert.Equal(105, rows[0].OrderN);
        Assert.Null(rows[1].OrderN);
        Assert.Equal("0000000105", rows[1].InvoiceNumber);
        Assert.Equal(40m, Assert.Single(PaymentMovements.Filter(orders, new() { OrderN = 105 }, invoices)).Amount);
        Assert.Equal(120m, Assert.Single(PaymentMovements.Filter(orders, new() { MethodN = 2 }, invoices)).Amount);
        Assert.Empty(PaymentMovements.Filter(orders, new() { Kind = PaymentEntryKind.Refund }, invoices));
        var entries = new[] { new PaymentRegisterRow { OrderN = 105 },
            new PaymentRegisterRow { InvoiceN = 45, InvoiceNumber = "0000000105" } }.AsQueryable();
        Assert.Equal(45, Assert.Single(PaymentRegisterQuery.Filter(entries, new() { Search = "№ 0000000105" })).InvoiceN);
    }

    [Fact]
    public void ReportsCombineAndPagePaymentsInSql()
    {
        using var db = new ShopDbContext(new DbContextOptionsBuilder<ShopDbContext>().UseSqlServer().Options);
        var all = PaymentMovements.Filter(db.OrderPayments, new() { From = Day, MethodN = 1 },
            db.StandalonePayments.Where(p => p.StandaloneInvoice.Invoice.CompanyN == 3));
        var sql = PaymentMovements.Rows(all).Skip(1).Take(20).ToQueryString();
        Assert.Contains("UNION ALL", sql);
        Assert.Contains("[StandalonePayments]", sql);
        Assert.Contains("OFFSET", sql);
        Assert.Contains("SUM(", all.GroupBy(p => p.Kind).Select(g => g.Sum(p => p.Amount)).ToQueryString());
        var register = PaymentRegisterQuery.Rows(db, 3, true, true);
        Assert.Contains("[StandalonePayments]", PaymentRegisterQuery.Subtotals(register).ToQueryString());
        Assert.DoesNotContain("[StandalonePayments]", PaymentRegisterQuery.Rows(db, null, true, true).ToQueryString());
    }

    [Theory]
    [InlineData(nameof(AdminPaymentsController.Standalone), false)]
    [InlineData(nameof(AdminPaymentsController.RecordStandalone), true)]
    public void PaymentAccessIncludesInvoiceAndPaymentPermissions(string action, bool recording)
    {
        var controller = typeof(AdminPaymentsController);
        var method = controller.GetMethod(action)!;
        var permissions = controller.GetCustomAttributes<RequirePermissionAttribute>()
            .Concat(method.GetCustomAttributes<RequirePermissionAttribute>()).SelectMany(a => a.Permissions).ToArray();
        Assert.Contains(PermissionCatalog.Payments.View, permissions);
        Assert.Contains(PermissionCatalog.Orders.View, permissions);
        Assert.Contains(PermissionCatalog.Sales.View, permissions);
        Assert.DoesNotContain(PermissionCatalog.Settings.Manage, permissions);
        Assert.Equal(recording, permissions.Contains(PermissionCatalog.Payments.Record));
        if (recording) Assert.NotNull(method.GetCustomAttribute<ValidateAntiForgeryTokenAttribute>());
    }
}
