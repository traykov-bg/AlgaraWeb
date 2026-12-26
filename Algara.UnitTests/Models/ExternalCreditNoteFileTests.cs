using Algara.Data.Data;
using Algara.Data.Models;
using Algara.Web.ShopMigrations;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;

namespace Algara.UnitTests.Models;

public sealed class ExternalCreditNoteFileTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OriginalBelongsToTheNewNoteAndNotItsSourceInvoice(bool advance)
    {
        using var db = new ShopDbContext(new DbContextOptionsBuilder<ShopDbContext>().UseSqlServer().Options);
        var original = new ExternalCreditNoteFile { FileName = "credit.pdf", Contents = [1] };
        var note = new InvoiceDetail
        {
            CompanyN = 9, InvoiceTypeN = InvoiceType.Credit, SourceInvoiceN = 110, OrderN = 584,
            CreditFile = original, DocumentN = advance ? null : 327, PaymentN = advance ? 184 : null
        };
        var invoice = new Invoice { CompanyN = 9, InvoiceTypeN = InvoiceType.Credit, Details = note };

        var key = db.Invoices.Add(invoice).Property(i => i.N);
        Assert.True(key.IsTemporary);
        Assert.Equal(key.CurrentValue, db.Entry(note).Property(c => c.InvoiceN).CurrentValue);
        Assert.Equal(key.CurrentValue, db.Entry(original).Property(f => f.InvoiceN).CurrentValue);
        Assert.Same(note, original.Details);
        Assert.Null(note.AdvanceFile);
        Assert.Same(original, Assert.Single(db.ExternalCreditNoteFiles.Local));
    }

    [Fact]
    public void MigrationRestrictsEachOriginalToOneNoteAndGuardsAgainstDataLoss()
    {
        var migration = new AddExternalCreditNoteFiles();
        var table = Assert.IsType<CreateTableOperation>(Assert.Single(migration.UpOperations));
        Assert.Equal("ExternalCreditNoteFiles", table.Name);
        Assert.Equal(new[] { "InvoiceN" }, table.PrimaryKey!.Columns);
        var link = Assert.Single(table.ForeignKeys);
        Assert.Equal("InvoiceCreditNotes", link.PrincipalTable);
        Assert.Equal(table.PrimaryKey.Columns, link.Columns);
        Assert.Equal(link.Columns, link.PrincipalColumns);
        Assert.Equal(ReferentialAction.Restrict, link.OnDelete);
        Assert.All(table.Columns, column => Assert.False(column.IsNullable));
        var check = Assert.Single(table.CheckConstraints).Sql;
        Assert.Contains("DATALENGTH([Contents]) BETWEEN 1 AND 5242880", check);
        Assert.Contains("LEN(LTRIM([FileName])) > 0", check);

        Assert.Collection(migration.DownOperations,
            operation =>
            {
                var guard = Assert.IsType<SqlOperation>(operation);
                Assert.Contains("IF EXISTS (SELECT 1 FROM [ExternalCreditNoteFiles]", guard.Sql);
                Assert.Contains("THROW", guard.Sql);
            },
            operation => Assert.Equal(table.Name, Assert.IsType<DropTableOperation>(operation).Name));
    }
}
