using Algara.Data.Data;
using Algara.Data.Models;
using Algara.Web.ShopMigrations;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations.Operations;

namespace Algara.UnitTests.Models;

public sealed class StandaloneInvoiceMappingTests
{
    private static ShopDbContext Context() =>
        new(new DbContextOptionsBuilder<ShopDbContext>().UseSqlServer().Options);

    [Fact]
    public void NewInvoicePropagatesOneKeyToCatalogGoodsAndFreeTextServicesWithoutAnOrder()
    {
        using var db = Context();
        var sale = new StandaloneInvoice { RecipientN = 9, RecipientSnapshot = "{}" };
        var invoice = new Invoice
        {
            CompanyN = 4, PartnerN = 8, InvoiceTypeN = InvoiceType.Sale, Standalone = sale,
            Items =
            [
                new() { StandaloneInvoice = sale, ProductN = 7, Quantity = 2, GrossUnitPrice = 190, Discount = 10 },
                new() { StandaloneInvoice = sale, IsService = true, Quantity = 1, GrossUnitPrice = 78 }
            ]
        };
        var key = db.Invoices.Add(invoice).Property(i => i.N);
        Assert.True(key.IsTemporary);
        Assert.Same(invoice, sale.Invoice);
        Assert.Equal(key.CurrentValue, db.Entry(sale).Property(s => s.InvoiceN).CurrentValue);
        Assert.All(invoice.Items, item =>
        {
            Assert.Null(item.DocumentItemN);
            Assert.Null(item.ReceiptDocumentN);
            Assert.Equal(key.CurrentValue, db.Entry(item).Property(i => i.InvoiceN).CurrentValue);
            Assert.Equal(key.CurrentValue, db.Entry(item).Property(i => i.StandaloneInvoiceN).CurrentValue);
        });
        Assert.Null(invoice.Items[1].ProductN);
        Assert.Empty(db.Orders.Local);
        Assert.Empty(db.Documents.Local);
        Assert.Empty(db.InvoiceReceipts.Local);
        Assert.Empty(db.StandalonePayments.Local);
    }

    [Fact]
    public void DocumentItemsRemainUniqueForStandardInvoicesAndOnlyManualServicesCanOmitProduct()
    {
        using var db = Context();
        var line = db.GetService<IDesignTimeModel>().Model.FindEntityType(typeof(InvoiceItem))!;
        Assert.Contains(line.GetIndexes(), i => i.IsUnique && i.GetFilter() == "[DocumentItemN] IS NOT NULL" &&
            i.Properties.Select(p => p.Name).SequenceEqual(["InvoiceN", "DocumentItemN"]));
        var sql = Assert.Single(line.GetCheckConstraints(), c => c.Name == "CK_InvoiceItems_Source").Sql;
        Assert.Contains("[DocumentItemN] IS NOT NULL AND [ProductN] IS NOT NULL", sql);
        Assert.Contains("[StandaloneInvoiceN] = [InvoiceN]", sql);
        Assert.Contains("[GrossUnitPrice] IS NOT NULL", sql);
        Assert.Contains("[ProductN] IS NOT NULL OR ([IsService] = 1 AND [VariantN] IS NULL)", sql);
        Assert.Equal(2, line.FindProperty(nameof(InvoiceItem.GrossUnitPrice))!.GetScale());
    }

    [Fact]
    public void OneWarehouseDocumentPerStandaloneInvoiceAndOneStockLinePerInvoicedGood()
    {
        using var db = Context();
        var model = db.GetService<IDesignTimeModel>().Model;
        var receipt = model.FindEntityType(typeof(Document))!;
        var item = model.FindEntityType(typeof(DocumentItem))!;
        var saleFk = Assert.Single(receipt.GetForeignKeys(), f => f.PrincipalEntityType.ClrType == typeof(StandaloneInvoice));
        var lineFk = Assert.Single(item.GetForeignKeys(), f => f.PrincipalEntityType.ClrType == typeof(InvoiceItem));
        foreach (var fk in new[] { saleFk, lineFk })
        {
            Assert.True(fk.IsUnique);
            Assert.False(fk.IsRequired);
            Assert.Equal(DeleteBehavior.Restrict, fk.DeleteBehavior);
            Assert.Contains(fk.DeclaringEntityType.GetIndexes(), i => i.IsUnique &&
                i.GetFilter() == $"[{fk.Properties.Single().Name}] IS NOT NULL");
        }
        var rule = Assert.Single(receipt.GetCheckConstraints(), c => c.Name == "CK_Documents_Sale").Sql;
        Assert.Contains("[OrderN] IS NOT NULL", rule);
        Assert.Contains("[StandaloneInvoiceN] IS NOT NULL AND [DocumentTypeN] = 1", rule);
        Assert.Contains("[OrderN] IS NULL AND [SourceDocumentN] IS NULL", rule);
        Assert.Contains(item.GetCheckConstraints(), c => c.Name == "CK_DocumentItems_InvoiceSource" &&
            c.Sql.Contains("[IsService] = 0"));
    }

    [Fact]
    public void PaymentsBelongToStandaloneInvoicesAndDoNotCreateOrderPaymentsOrAllocations()
    {
        using var db = Context();
        var payment = db.GetService<IDesignTimeModel>().Model.FindEntityType(typeof(StandalonePayment))!;
        Assert.Contains(payment.GetForeignKeys(), f => f.PrincipalEntityType.ClrType == typeof(StandaloneInvoice) &&
            f.IsRequired && !f.IsUnique && f.DeleteBehavior == DeleteBehavior.Restrict);
        Assert.Contains(payment.GetIndexes(), i => i.IsUnique && i.Properties.Single().Name == "SubmissionId");
        Assert.Contains(payment.GetCheckConstraints(), c => c.Sql.Contains("[Amount] > 0"));
        var sale = new StandaloneInvoice { InvoiceN = 72, RecipientN = 6 };
        db.StandaloneInvoices.Attach(sale);
        var first = new StandalonePayment { StandaloneInvoice = sale, Amount = 120, SubmissionId = Guid.NewGuid() };
        var second = new StandalonePayment { StandaloneInvoice = sale, Amount = 300, SubmissionId = Guid.NewGuid() };
        db.StandalonePayments.AddRange(first, second);
        Assert.Equal(420, sale.Payments.Sum(p => p.Amount));
        Assert.All(sale.Payments, p => Assert.Equal(72, p.InvoiceN));
        Assert.Empty(db.OrderPayments.Local);
    }

    [Fact]
    public async Task PostedPaymentsCannotBeRewrittenOrDeleted()
    {
        using var db = Context();
        var payment = new StandalonePayment { N = 23, InvoiceN = 12, Amount = 120 };
        db.Attach(payment);
        payment.Amount = 1;
        var edit = Assert.Throws<InvalidOperationException>(() => db.SaveChanges());
        Assert.Contains("immutable", edit.Message);
        db.Remove(payment);
        var delete = await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
        Assert.Contains("immutable", delete.Message);
    }

    [Fact]
    public void RollbackIsGuardedBeforeAnyDataOrConstraintsAreRemoved()
    {
        var migration = new AddStandaloneInvoices();
        var guard = Assert.IsType<SqlOperation>(migration.DownOperations.First());
        Assert.Contains("IF EXISTS (SELECT 1 FROM [StandaloneInvoices])", guard.Sql);
        Assert.Contains("THROW", guard.Sql);
        Assert.DoesNotContain(migration.UpOperations, operation =>
            operation is DropTableOperation or DropColumnOperation or DeleteDataOperation);
        Assert.DoesNotContain(migration.UpOperations.OfType<AlterColumnOperation>(), a => a.Table != "InvoiceItems");
        Assert.DoesNotContain(migration.DownOperations.OfType<AlterColumnOperation>(), a => a.DefaultValue != null);
    }
}
