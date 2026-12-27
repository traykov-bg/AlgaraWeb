using Algara.Data.Data;
using Algara.Data.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;

namespace Algara.UnitTests.Models;

public sealed class SupplierReturnMappingTests
{
    private static ShopDbContext Context() =>
        new(new DbContextOptionsBuilder<ShopDbContext>().UseSqlServer().Options);

    [Fact]
    public void ReturnAmountsBelongToOneStockLineButAllowRepeatedPartialReturns()
    {
        using var db = Context();
        var type = db.GetService<IDesignTimeModel>().Model.FindEntityType(typeof(SupplierReturnLine))!;
        Assert.Equal("DocumentItemN", Assert.Single(type.FindPrimaryKey()!.Properties).Name);
        Assert.Equal("TR_SupplierReturnLines_Totals", Assert.Single(type.GetDeclaredTriggers()).ModelName);
        Assert.False(type.IsSqlOutputClauseUsed());
        var source = type.FindNavigation(nameof(SupplierReturnLine.InvoiceItem))!.ForeignKey;
        Assert.False(source.IsRequired);
        Assert.False(source.IsUnique);
        Assert.All(type.GetForeignKeys(), fk => Assert.Equal(DeleteBehavior.Restrict, fk.DeleteBehavior));
        Assert.Contains("[NetAmount] >= 0 AND [VatAmount] >= 0", Assert.Single(type.GetCheckConstraints()).Sql);
        var item = new DocumentItem { Quantity = -1, SourceDocumentItemN = 9,
            SupplierReturn = new() { InvoiceItemN = 55, NetAmount = 8.33m, VatAmount = 1.67m } };
        db.Add(item);
        var key = db.Entry(item).Property(i => i.N);
        Assert.True(key.IsTemporary);
        Assert.Equal(key.CurrentValue, db.Entry(item.SupplierReturn).Property(r => r.DocumentItemN).CurrentValue);
        Assert.Same(item, item.SupplierReturn.DocumentItem);
        Assert.Null(item.SourceInvoiceItemN);
    }

    [Fact]
    public void AReturnCanBeConfirmedOnlyOncePerOriginalInvoice()
    {
        using var db = Context();
        var type = db.GetService<IDesignTimeModel>().Model.FindEntityType(typeof(SupplierInvoiceDetail))!;
        var link = type.FindNavigation(nameof(SupplierInvoiceDetail.ReturnDocument))!.ForeignKey;
        Assert.False(link.IsRequired);
        Assert.Equal(DeleteBehavior.Restrict, link.DeleteBehavior);
        var index = Assert.Single(type.GetIndexes(), i => i.IsUnique &&
            i.Properties.Select(p => p.Name).SequenceEqual(["ReturnDocumentN", "SourceInvoiceN"]));
        Assert.Equal("[ReturnDocumentN] IS NOT NULL", index.GetFilter());
        Assert.Contains("[SourceInvoiceN] IS NOT NULL AND [IsExpense] = 0",
            Assert.Single(type.GetCheckConstraints(), c => c.Name == "CK_SupplierInvoiceDetails_Return").Sql);
    }

    [Fact]
    public void RefundIsSignedAndOffsetHasTwoDistinctExpenseOrDeliveryOwners()
    {
        using var db = Context();
        var model = db.GetService<IDesignTimeModel>().Model;
        var payment = model.FindEntityType(typeof(SupplierPayment))!;
        Assert.Equal("[Amount] <> 0", Assert.Single(payment.GetCheckConstraints(),
            c => c.Name == "CK_SupplierPayments_Amount").Sql);
        var offset = model.FindEntityType(typeof(SupplierOffset))!;
        var checks = offset.GetCheckConstraints().ToDictionary(c => c.Name!, c => c.Sql);
        Assert.Equal("[Amount] > 0", checks["CK_SupplierOffsets_Amount"]);
        Assert.Contains("[DocumentN] <> [TargetDocumentN]", checks["CK_SupplierOffsets_Distinct"]);
        Assert.Contains("[InvoiceN] <> [TargetInvoiceN]", checks["CK_SupplierOffsets_Distinct"]);
        Assert.All(offset.GetForeignKeys(), fk => Assert.Equal(DeleteBehavior.Restrict, fk.DeleteBehavior));
        foreach (var prefix in new[] { "", "Target" })
        {
            var check = checks["CK_SupplierOffsets_" + (prefix == "" ? "Source" : "Target")];
            Assert.Contains($"[{prefix}DocumentN] IS NULL AND [{prefix}InvoiceN] IS NOT NULL", check);
            Assert.Contains($"[{prefix}DocumentN] IS NOT NULL AND [{prefix}InvoiceN] IS NULL", check);
            var expense = Assert.Single(offset.GetForeignKeys(), fk =>
                fk.PrincipalEntityType.ClrType == typeof(SupplierInvoiceDetail) &&
                fk.Properties[0].Name == prefix + "InvoiceN");
            Assert.Equal(["InvoiceN", "IsExpense"], expense.PrincipalKey.Properties.Select(p => p.Name));
            Assert.Contains($"WHEN [{prefix}InvoiceN] IS NOT NULL THEN CONVERT(bit, 1)",
                expense.Properties[1].GetComputedColumnSql());
        }
        Assert.Contains(offset.GetIndexes(), i => i.IsUnique &&
            i.Properties.Select(p => p.Name).SequenceEqual(["SubmissionId"]));
        Assert.Equal("SYSDATETIMEOFFSET()", offset.FindProperty("ServerCreatedAt")!.GetDefaultValueSql());
        Assert.Contains("SWITCHOFFSET", offset.FindProperty(nameof(SupplierOffset.CreatedAtUtc))!.GetComputedColumnSql());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void PostedOffsetsAndReturnAmountsAreImmutable(bool delete)
    {
        using var db = Context();
        var offset = new SupplierOffset { N = 15, DocumentN = 1, TargetDocumentN = 2, Amount = 10m };
        db.Attach(offset);
        if (delete) db.Remove(offset);
        else offset.Amount = 20m;
        Assert.Contains("immutable", Assert.Throws<InvalidOperationException>(() => db.SaveChanges()).Message);
        db.ChangeTracker.Clear();
        var row = new SupplierReturnLine { DocumentItemN = 81, NetAmount = 10m };
        db.Attach(row);
        if (delete) db.Remove(row);
        else row.InvoiceItemN = 8;
        Assert.Contains("immutable", Assert.Throws<InvalidOperationException>(() => db.SaveChanges()).Message);
    }

    [Theory]
    [InlineData(InvoiceType.Debit, false)]
    [InlineData(InvoiceType.Credit, true)]
    public void OnlyAGoodsCreditCanConfirmAPhysicalReturn(int type, bool service)
    {
        using var db = Context();
        var supplier = new SupplierInvoiceDetail { SourceInvoiceN = 13, ReturnDocumentN = 81, Reason = "Return" };
        decimal net = type == InvoiceType.Credit ? -10m : 10m;
        var invoice = new Invoice
        {
            CompanyN = 9, PartnerN = 8, InvoiceTypeN = type, Direction = DocumentDirection.Incoming,
            InvoiceNumberN = InvoiceNumber.Received, Number = "3", Status = "Received", Supplier = supplier,
            InvoiceDate = new(2026, 12, 27), NetAmount = net, TotalAmount = net,
            Items = [new InvoiceItem
            {
                SupplierInvoice = supplier, Name = "Item", Unit = "pc", IsService = service,
                LineType = type == InvoiceType.Credit ? InvoiceLineType.Credit : InvoiceLineType.Debit,
                ProductN = service ? null : 8, SourceInvoiceItemN = 31,
                Quantity = 1, UnitPrice = net, NetAmount = net, TotalAmount = net
            }]
        };
        db.Add(invoice);
        Assert.Contains("do not match", Assert.Throws<InvalidOperationException>(() => db.SaveChanges()).Message);
    }
}
