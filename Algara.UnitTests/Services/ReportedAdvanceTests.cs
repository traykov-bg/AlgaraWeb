using Algara.Data.Data;
using Algara.Data.Models;
using Algara.Web.Services.Warehouse;
using Microsoft.EntityFrameworkCore;

namespace Algara.UnitTests.Services;

public sealed class ReportedAdvanceTests
{
    private static SalesReportSource Source(int order, decimal amount, string kind, long? payment, int company = 4) =>
        new()
        {
            OrderN = order, PaymentN = payment, Kind = kind, TotalAmount = amount,
            Report = new SalesReport { CompanyN = company }
        };

    [Fact]
    public void UnsettledAdvancesStaySeparateFromReportedGoodsAndOtherOrders()
    {
        SalesReportSource[] sources =
        [
            Source(590, 360m, "Deposit", 185),
            Source(590, -359.99m, "Refund", 186),
            Source(590, -0.01m, "Credit", null),
            Source(591, 360m, "Deposit", 187),
            Source(591, -60m, "Refund", 188),
            Source(591, -300m, "Deduction", 187),
            Source(592, 360m, "Deposit", 189),
            Source(592, -360m, "Refund", 190),
            Source(593, 1200m, "Sale", null),
            Source(594, 180m, "Deposit", 191),
            Source(594, -180m, "Refund", 192, company: 5)
        ];
        Assert.Equal(new[] { 590, 594 }, SalesQueries.UnsettledDepositOrders(sources.AsQueryable()).Distinct().Order());
    }

    [Fact]
    public void SqlServerCanTestOutstandingMoneyForBothAnOrderAndItsIncomingTransfers()
    {
        using var db = new ShopDbContext(new DbContextOptionsBuilder<ShopDbContext>().UseSqlServer().Options);
        var outstanding = SalesQueries.UnsettledDepositOrders(db.SalesReportSources);
        var rows = db.Orders.Select(o => new { o.N, ReportedDeposit = outstanding.Contains(o.N) });
        int[] previousOrders = [590, 591];
        Assert.Contains("SalesReportSources", rows.ToQueryString());
        Assert.Contains("SalesReportSources", outstanding.Where(n => previousOrders.Contains(n)).ToQueryString());
    }
}
