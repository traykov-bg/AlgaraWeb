using Algara.Data.Data;
using Algara.Data.Models;
using Algara.Web.ShopMigrations;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations.Operations;

namespace Algara.UnitTests.Models;

public sealed class ExternalSaleFileTests
{
    [Fact]
    public void OriginalFollowsTheNewInvoiceAndTheSelectedReceipt()
    {
        using var db = new ShopDbContext(new DbContextOptionsBuilder<ShopDbContext>().UseSqlServer().Options);
        var original = new ExternalSaleFile { FileName = "sale.pdf", Contents = [1] };
        var receipt = new InvoiceReceipt { DocumentN = 325, OrderN = 584, ExternalFile = original };
        var invoice = new Invoice { Receipts = [receipt] };

        var key = db.Invoices.Add(invoice).Property(i => i.N);
        Assert.True(key.IsTemporary);
        Assert.Equal(key.CurrentValue, db.Entry(original).Property(f => f.InvoiceN).CurrentValue);
        Assert.Equal(receipt.DocumentN, original.DocumentN);
        Assert.Same(receipt, original.Receipt);
        Assert.Same(original, Assert.Single(db.ExternalSaleFiles.Local));
    }

    [Fact]
    public void MigrationRequiresOneOriginalPerInvoiceAndGuardsAgainstDataLoss()
    {
        var migration = new AddExternalSaleFiles();
        var table = Assert.Single(migration.UpOperations.OfType<CreateTableOperation>());
        Assert.Equal(new[] { "InvoiceN" }, table.PrimaryKey!.Columns);
        var link = Assert.Single(table.ForeignKeys);
        Assert.Equal("InvoiceReceipts", link.PrincipalTable);
        Assert.Equal(new[] { "InvoiceN", "DocumentN" }, link.Columns);
        Assert.Equal(link.Columns, link.PrincipalColumns);
        Assert.Equal(Microsoft.EntityFrameworkCore.Migrations.ReferentialAction.Restrict, link.OnDelete);
        Assert.Contains("DATALENGTH([Contents]) BETWEEN 1 AND 5242880", Assert.Single(table.CheckConstraints).Sql);

        Assert.Collection(migration.DownOperations,
            operation =>
            {
                var guard = Assert.IsType<SqlOperation>(operation);
                Assert.Contains("IF EXISTS (SELECT 1 FROM [ExternalSaleFiles]", guard.Sql);
                Assert.Contains("THROW", guard.Sql);
            },
            operation => Assert.Equal(table.Name, Assert.IsType<DropTableOperation>(operation).Name));
    }
}
