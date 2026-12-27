using Algara.Data.Data;
using Algara.Data.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;

namespace Algara.UnitTests.Models;

public sealed class SupplierInvoiceMappingTests
{
    private static ShopDbContext Context() =>
        new(new DbContextOptionsBuilder<ShopDbContext>().UseSqlServer().Options);

    [Fact]
    public void OriginalAndReasonBelongToOneSupplierDocumentAndAreOptionalForGoods()
    {
        using var db = Context();
        var type = db.GetService<IDesignTimeModel>().Model.FindEntityType(typeof(SupplierInvoiceDetail))!;
        Assert.Equal("InvoiceN", Assert.Single(type.FindPrimaryKey()!.Properties).Name);
        Assert.True(type.FindNavigation(nameof(SupplierInvoiceDetail.Invoice))!.ForeignKey.IsUnique);
        Assert.False(type.FindNavigation(nameof(SupplierInvoiceDetail.SourceInvoice))!.ForeignKey.IsRequired);
        Assert.All(type.GetForeignKeys(), fk => Assert.Equal(DeleteBehavior.Restrict, fk.DeleteBehavior));
        Assert.Equal(1000, type.FindProperty(nameof(SupplierInvoiceDetail.Reason))!.GetMaxLength());
        var source = Assert.Single(type.GetCheckConstraints(), c => c.Name == "CK_SupplierInvoiceDetails_Source").Sql;
        Assert.Contains("[SourceInvoiceN] <> [InvoiceN]", source);
        Assert.Contains("[IsExpense] = 0", source);
        var file = Assert.Single(type.GetCheckConstraints(), c => c.Name == "CK_SupplierInvoiceDetails_File").Sql;
        Assert.Contains("[Contents] IS NULL AND [FileName] IS NULL", file);
        Assert.Contains("BETWEEN 1 AND 5242880", file);
        var sql = db.SupplierInvoiceDetails.Select(d => new { d.Invoice.Number, d.FileName }).ToQueryString();
        Assert.DoesNotContain("[Contents]", sql);
    }

    [Fact]
    public void PartialDeliveriesAndMultiLineSupplierNotesKeepCustomerRestrictions()
    {
        using var db = Context();
        var item = db.GetService<IDesignTimeModel>().Model.FindEntityType(typeof(InvoiceItem))!;
        Assert.Contains(item.GetIndexes(), i => i.IsUnique &&
            i.GetFilter() == "[LineType] IN (2, 4) AND [SupplierInvoiceN] IS NULL");
        Assert.Contains(item.GetIndexes(), i => i.IsUnique &&
            i.Properties.Select(p => p.Name).SequenceEqual(["InvoiceN", "DocumentItemN"]));
        Assert.Contains(item.GetIndexes(), i => i.IsUnique &&
            i.Properties.Select(p => p.Name).SequenceEqual(["InvoiceN", "SourceInvoiceItemN"]));
        var source = Assert.Single(item.GetCheckConstraints(), c => c.Name == "CK_InvoiceItems_Source").Sql;
        Assert.Contains("[SupplierInvoiceN] = [InvoiceN]", source);
        Assert.Contains("[LineType] IN (4,5) AND [Quantity] = 1 AND [DocumentItemN] IS NULL", source);
        Assert.Contains("[IsService] = 0 AND [DocumentItemN] IS NOT NULL", source);
        Assert.Contains("[IsService] = 1 AND [DocumentItemN] IS NULL", source);
        Assert.Contains("[VatRate] = 20 OR [SupplierInvoiceN] IS NOT NULL",
            Assert.Single(item.GetCheckConstraints(), c => c.Name == "CK_InvoiceItems_Values").Sql);
    }

    [Fact]
    public void OnlyAnExpenseInvoiceCanReplaceDeliveryAsTheSinglePaymentOwner()
    {
        using var db = Context();
        var type = db.GetService<IDesignTimeModel>().Model.FindEntityType(typeof(SupplierPayment))!;
        Assert.False(type.FindNavigation(nameof(SupplierPayment.Document))!.ForeignKey.IsRequired);
        Assert.False(type.FindNavigation(nameof(SupplierPayment.Invoice))!.ForeignKey.IsRequired);
        var source = Assert.Single(type.GetCheckConstraints(), c => c.Name == "CK_SupplierPayments_Source").Sql;
        Assert.Contains("[DocumentN] IS NULL AND [InvoiceN] IS NOT NULL", source);
        Assert.Contains("[DocumentN] IS NOT NULL AND [InvoiceN] IS NULL", source);
        var fk = Assert.Single(type.GetForeignKeys(), f => f.PrincipalEntityType.ClrType == typeof(SupplierInvoiceDetail));
        Assert.Equal(["InvoiceN", "IsExpense"], fk.PrincipalKey.Properties.Select(p => p.Name));
        Assert.Contains("WHEN [InvoiceN] IS NOT NULL THEN CONVERT(bit, 1)", fk.Properties[1].GetComputedColumnSql());
        Assert.Equal(DeleteBehavior.Restrict, fk.DeleteBehavior);
    }

    private static Invoice Expense()
    {
        var supplier = new SupplierInvoiceDetail { IsExpense = true };
        return new()
        {
            CompanyN = 9, PartnerN = 8, InvoiceTypeN = InvoiceType.Sale, Direction = DocumentDirection.Incoming,
            InvoiceNumberN = InvoiceNumber.Received, Number = "3", Status = "Received", Supplier = supplier,
            InvoiceDate = new(2026, 12, 27), DueOn = new(2026, 12, 31), NetAmount = 10, TotalAmount = 10,
            Items = [new InvoiceItem { SupplierInvoice = supplier, Name = "Transport", Unit = "pc", IsService = true,
                Quantity = 1, UnitPrice = 10, NetAmount = 10, TotalAmount = 10 }]
        };
    }

    [Fact]
    public void InvoiceDetailsAndExpenseLinesShareTheGeneratedInvoiceKey()
    {
        using var db = Context();
        var invoice = Expense();
        db.Add(invoice);
        var key = db.Entry(invoice).Property(i => i.N);
        Assert.True(key.IsTemporary);
        Assert.Equal(key.CurrentValue, db.Entry(invoice.Supplier!).Property(d => d.InvoiceN).CurrentValue);
        var line = db.Entry(Assert.Single(invoice.Items));
        Assert.Equal(key.CurrentValue, line.Property(l => l.InvoiceN).CurrentValue);
        Assert.Equal(key.CurrentValue, line.Property(l => l.SupplierInvoiceN).CurrentValue);
        Assert.Empty(db.Documents.Local);
        Assert.Empty(db.StandaloneInvoices.Local);
    }

    [Theory]
    [InlineData("customer")]
    [InlineData("delivery")]
    [InlineData("missingDue")]
    [InlineData("noteWithoutOriginal")]
    [InlineData("wrongOwner")]
    public void SupplierLinesCannotMixSourcesOrUseCustomerLinks(string error)
    {
        using var db = Context();
        var invoice = Expense();
        var item = invoice.Items.Single();
        switch (error)
        {
            case "customer": item.ReceiptDocumentN = 5; break;
            case "delivery": item.DocumentItemN = 5; break;
            case "missingDue": invoice.DueOn = null; break;
            case "noteWithoutOriginal":
                invoice.InvoiceTypeN = InvoiceType.Debit;
                item.LineType = InvoiceLineType.Debit;
                invoice.Supplier!.IsExpense = false;
                break;
            case "wrongOwner": item.SupplierInvoice = null; break;
        }
        db.Add(invoice);
        Assert.Contains("do not match", Assert.Throws<InvalidOperationException>(() => db.SaveChanges()).Message);
    }

    [Theory]
    [InlineData(InvoiceType.Sale)]
    [InlineData(InvoiceType.Credit)]
    [InlineData(InvoiceType.Debit)]
    public void OriginalNumbersCannotBeReplacedAndFillingOneCannotChangeAmounts(int type)
    {
        using var db = Context();
        var invoice = new Invoice { N = 15, CompanyN = 9, PartnerN = 8, InvoiceTypeN = type, Status = "Received",
            Direction = DocumentDirection.Incoming, InvoiceNumberN = InvoiceNumber.Received, Number = "3" };
        db.Attach(invoice);
        invoice.Number = "00003";
        invoice.IsSupplierNumber = true;
        invoice.TotalAmount = 120;
        Assert.Contains("immutable", Assert.Throws<InvalidOperationException>(() => db.SaveChanges()).Message);
        db.ChangeTracker.Clear();
        db.Attach(invoice);
        invoice.Number = "00004";
        Assert.Contains("immutable", Assert.Throws<InvalidOperationException>(() => db.SaveChanges()).Message);
        Assert.True(db.Entry(invoice).Property(i => i.IsSupplierNumber).Metadata.IsConcurrencyToken);
    }
}
