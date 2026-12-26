using Algara.Data.Data;
using Algara.Data.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;

namespace Algara.UnitTests.Models;

public sealed class SalesReportMappingTests
{
    private static ShopDbContext Context() =>
        new(new DbContextOptionsBuilder<ShopDbContext>().UseSqlServer().Options);

    [Fact]
    public void MonthlyReportAndItsInvoiceShareAnIssuerAndOnlyOnePeriodCanClose()
    {
        using var db = Context();
        var type = db.GetService<IDesignTimeModel>().Model.FindEntityType(typeof(SalesReport))!;
        Assert.Equal("InvoiceN", Assert.Single(type.FindPrimaryKey()!.Properties).Name);
        var invoice = Assert.Single(type.GetForeignKeys());
        Assert.Equal(typeof(Invoice), invoice.PrincipalEntityType.ClrType);
        Assert.Equal(new[] { "InvoiceN", "CompanyN" }, invoice.Properties.Select(p => p.Name));
        Assert.Equal(new[] { "N", "CompanyN" }, invoice.PrincipalKey.Properties.Select(p => p.Name));
        Assert.Equal(DeleteBehavior.Restrict, invoice.DeleteBehavior);
        Assert.Contains(type.GetIndexes(), i => i.IsUnique && i.GetFilter() == "[IsSingle] = 0" &&
            i.Properties.Select(p => p.Name).SequenceEqual(["CompanyN", "Period"]));
        Assert.Contains(type.GetCheckConstraints(), c => c.Sql.Contains("DAY([Period]) = 1"));
        Assert.Contains(type.GetCheckConstraints(), c => c.Sql.Contains("ISJSON([Snapshot])"));
    }

    [Fact]
    public void ADocumentIsReservedOnceButAnAdvanceCanAlsoSupplyOneDeduction()
    {
        using var db = Context();
        var type = db.GetService<IDesignTimeModel>().Model.FindEntityType(typeof(SalesReportSource))!;
        Assert.Contains(type.GetIndexes(), i => i.IsUnique && i.GetFilter() == "[DocumentN] IS NOT NULL" &&
            i.Properties.Select(p => p.Name).SequenceEqual(["DocumentN"]));
        Assert.Contains(type.GetIndexes(), i => i.IsUnique && i.GetFilter() == "[PaymentN] IS NOT NULL" &&
            i.Properties.Select(p => p.Name).SequenceEqual(["PaymentN", "Kind"]));
        var payment = Assert.Single(type.GetForeignKeys(), f => f.PrincipalEntityType.ClrType == typeof(OrderPayment));
        Assert.Equal(new[] { "PaymentN", "OrderN" }, payment.Properties.Select(p => p.Name));
        Assert.All(type.GetForeignKeys(), fk => Assert.Equal(DeleteBehavior.Restrict, fk.DeleteBehavior));
        Assert.Contains(type.GetCheckConstraints(), c => c.Sql.Contains("[NetAmount] + [VatAmount] = [TotalAmount]"));
    }

    [Fact]
    public void TheGeneratedInvoiceKeyPropagatesToItsReportAndSignedRowsInOneGraph()
    {
        using var db = Context();
        var report = new SalesReport
        {
            Invoice = new Invoice { CompanyN = 9, InvoiceTypeN = InvoiceType.SalesReport },
            CompanyN = 9, Period = new(2026, 12, 1),
            Sources =
            [
                new() { Kind = "Credit", OrderN = 590, DocumentN = 329, TotalAmount = -60, NetAmount = -50, VatAmount = -10 },
                new() { Kind = "Deposit", OrderN = 591, PaymentN = 185, TotalAmount = 60, NetAmount = 50, VatAmount = 10 }
            ]
        };
        db.SalesReports.Add(report);
        var key = db.Entry(report.Invoice).Property(i => i.N);
        Assert.True(key.IsTemporary);
        Assert.Equal(key.CurrentValue, db.Entry(report).Property(r => r.InvoiceN).CurrentValue);
        Assert.All(report.Sources, s =>
        {
            Assert.Same(report, s.Report);
            Assert.Equal(key.CurrentValue, db.Entry(s).Property(x => x.InvoiceN).CurrentValue);
        });
        Assert.Empty(db.ChangeTracker.Entries<InvoiceItem>());
        Assert.Empty(db.ChangeTracker.Entries<InvoiceReceipt>());
    }
}
