using Algara.Data.Data;
using Algara.Data.Models;
using Algara.Web.Services.Payments;
using Algara.Web.Services.Warehouse;
using Algara.Web.ViewModels.Admin;
using Microsoft.EntityFrameworkCore;

namespace Algara.UnitTests.Services;

public sealed class WarehouseSupplierBalanceTests
{
    private static WarehouseDocumentPage Delivery(decimal paid) => new()
    {
        Document = new Document
        {
            DocumentTypeN = DocumentType.Receipt, Direction = DocumentDirection.Incoming,
            NetAmount = 300m, VatAmount = 60m, TotalAmount = 360m,
            Items = [new DocumentItem { N = 8, Quantity = 4, StockValue = 300m }],
            SupplierPayments = [new SupplierPayment { Amount = paid }]
        },
        InvoicedUnits = new() { [8] = 2 },
        SupplierDocuments = [new(10, InvoiceType.Sale, "000013", false, new DateOnly(2026, 12, 27), 180m)]
    };

    [Theory]
    [InlineData(100, 0, 260)]
    [InlineData(100, -30, 230)]
    [InlineData(100, 12, 272)]
    [InlineData(360, -18, -18)]
    public void PartialBillingAndNotesKeepStockAndAmountsAlreadyPaid(int paid, int adjustment, int balance)
    {
        var page = Delivery(paid);
        page.Adjustment = adjustment;
        if (adjustment != 0)
            page.SupplierDocuments.Add(new(11, adjustment < 0 ? InvoiceType.Credit : InvoiceType.Debit,
                "000014", false, new DateOnly(2026, 12, 27), adjustment));
        Assert.Equal(2, page.RemainingUnits);
        Assert.Equal(180m, page.RemainingAmount);
        Assert.Equal((decimal)paid, page.Paid);
        Assert.Equal((decimal)balance, page.Balance);
        Assert.Equal(300m, Assert.Single(page.Document.Items).StockValue);
        var bill = new WarehouseBill { Total = 360m, Paid = paid, Adjustment = adjustment };
        Assert.Equal(page.AdjustedTotal, bill.AdjustedTotal);
        Assert.Equal(page.Balance, bill.Balance);

        page.InvoicedUnits[8] += 2;
        page.SupplierDocuments.Add(new(12, InvoiceType.Sale, "000015", false, new DateOnly(2026, 12, 28), 180m));
        Assert.Equal(0, page.RemainingUnits);
        Assert.Equal(0m, page.RemainingAmount);
        Assert.Equal((decimal)balance, page.Balance);
    }

    [Theory]
    [InlineData("debts", null, true)]
    [InlineData("debts", 9, false)]
    [InlineData("deliveries", null, false)]
    public void OnlyCompanyDebtsIncludeStandaloneExpenseInvoices(string tab, int? storeN, bool expenses)
    {
        using var db = new ShopDbContext(new DbContextOptionsBuilder<ShopDbContext>().UseSqlServer().Options);
        var page = new WarehousePage
        {
            CompanyN = 3, Today = new DateOnly(2026, 12, 27),
            Filter = new WarehouseFilter
            {
                Tab = tab, StoreN = storeN, PartnerN = 12, Q = "Дъб", State = "refund",
                From = new DateOnly(2026, 12, 1), To = new DateOnly(2026, 12, 31)
            }
        };
        var bills = new WarehouseQueries(db, TimeProvider.System).SupplierBills(page);
        var sql = bills.OrderBy(r => r.DueOn).ThenBy(r => r.N).ThenBy(r => r.IsExpense).Take(20).ToQueryString();
        Assert.Contains("[SupplierPayments]", sql);
        Assert.Contains("[SourceInvoiceItemN]", sql);
        Assert.DoesNotContain("[Contents]", sql);
        // The delivery subtotal itself unions price notes, returns and both offset legs.
        Assert.Contains("[SupplierOffsets]", sql);
        Assert.Contains("[ReturnDocumentN]", sql);
        Assert.Equal(expenses, sql.Contains("[TargetInvoiceN]"));
        var totals = bills.GroupBy(r => 1).Select(g => new
        {
            Due = g.Sum(r => r.Total + r.Adjustment > r.Paid ? r.Total + r.Adjustment - r.Paid : 0m),
            Refund = g.Sum(r => r.Total + r.Adjustment < r.Paid ? r.Paid - r.Total - r.Adjustment : 0m)
        }).ToQueryString();
        Assert.Contains("GROUP BY", totals);
        Assert.Contains("SUM(", totals);
    }

    [Fact]
    public void ExpensePaymentIsSeparateFromDeliveryWithSameKeyAndNumber()
    {
        var expense = new PaymentRegisterRow
        {
            N = 1, Kind = PaymentRegisterKind.Supplier, InvoiceN = 7, InvoiceNumber = "00101", Amount = -20m
        };
        var delivery = new PaymentRegisterRow
        {
            N = 2, Kind = PaymentRegisterKind.Supplier, DocumentN = 7, Number = "00101", Amount = -100m
        };
        var rows = new[] { expense, delivery }.AsQueryable();
        var totals = new PaymentRegisterTotals(PaymentRegisterQuery.Subtotals(rows).ToList());
        Assert.Equal(-120m, totals.Supplier);
        Assert.Equal(0m, totals.Customer);
        Assert.Same(delivery, Assert.Single(PaymentRegisterQuery.Filter(rows, new() { DocumentN = 7 })));
        Assert.Same(expense, Assert.Single(PaymentRegisterQuery.Filter(rows, new() { Search = "№ 00101" })));
        Assert.Equal(40m, new WarehouseBill { IsExpense = true, Total = 60m, Paid = 20m }.Balance);

        using var db = new ShopDbContext(new DbContextOptionsBuilder<ShopDbContext>().UseSqlServer().Options);
        var supplier = PaymentRegisterQuery.Filter(PaymentRegisterQuery.Rows(db, 3, true, true), new() { Kind = PaymentRegisterKind.Supplier });
        var sql = PaymentRegisterQuery.Page(supplier, 1, 20).ToQueryString();
        Assert.Contains("[IsExpense]", sql);
        Assert.Contains("[SupplierPayments]", sql);
        Assert.DoesNotContain("[Contents]", sql);
    }
}
