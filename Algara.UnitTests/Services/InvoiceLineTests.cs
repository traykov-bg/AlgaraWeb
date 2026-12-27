using Algara.Data.Data;
using Algara.Data.Models;
using Algara.Web.Services.Warehouse;
using Algara.Web.ViewModels.Admin;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;

namespace Algara.UnitTests.Services;

public sealed class InvoiceLineTests
{
    // Supply the same issued advance navigation that the reprint query eagerly loads.
    internal static void LoadAdvances(Invoice invoice, params AdvanceDeduction[] advances)
    {
        foreach (var row in invoice.Items.Where(i => i.LineType == InvoiceLineType.AdvanceDeduction))
        {
            var a = advances.Single(a => a.SourceInvoiceItemN == row.SourceInvoiceItemN);
            row.SourceInvoiceItem = new InvoiceItem
            {
                N = a.SourceInvoiceItemN, InvoiceN = a.InvoiceN, LineType = InvoiceLineType.Advance,
                NetAmount = a.Net, VatAmount = a.Vat, TotalAmount = a.Total,
                Invoice = new Invoice { N = a.InvoiceN, InvoiceTypeN = InvoiceType.Advance,
                    Number = a.Number, InvoiceDate = a.InvoiceDate }
            };
        }
    }

    private static ShopDbContext Context() =>
        new(new DbContextOptionsBuilder<ShopDbContext>().UseSqlServer().Options);

    [Fact]
    public void EveryLineTypeHasAStableKeyAndBulgarianName()
    {
        using var db = Context();
        var model = db.GetService<IDesignTimeModel>().Model;
        var types = model.FindEntityType(typeof(InvoiceLineTypeDefinition))!;
        Assert.Equal("InvoiceLineTypes", types.GetTableName());
        var key = Assert.Single(types.FindPrimaryKey()!.Properties);
        Assert.Equal(nameof(InvoiceLineTypeDefinition.N), key.Name);
        Assert.Equal(ValueGenerated.Never, key.ValueGenerated);
        var names = types.GetSeedData().ToDictionary(
            row => (InvoiceLineType)row[nameof(InvoiceLineTypeDefinition.N)]!,
            row => (string)row[nameof(InvoiceLineTypeDefinition.Name)]!);
        Assert.Equal(Enum.GetValues<InvoiceLineType>(), names.Keys.Order());
        Assert.Equal("Стока или услуга по фактура или проформа", names[InvoiceLineType.Sale]);
        Assert.Equal("Аванс", names[InvoiceLineType.Advance]);
        Assert.Equal("Приспадане на аванс", names[InvoiceLineType.AdvanceDeduction]);
        Assert.Equal("Кредитно известие", names[InvoiceLineType.Credit]);
        Assert.Equal("Увеличение на цена по дебитно известие", names[InvoiceLineType.Debit]);
        Assert.Equal("Допълнителна услуга по дебитно известие", names[InvoiceLineType.AdditionalService]);
    }

    [Fact]
    public void InvoiceItemsRequireAnExistingLineTypeAndProtectItFromDeletion()
    {
        using var db = Context();
        var item = db.Model.FindEntityType(typeof(InvoiceItem))!;
        var fk = Assert.Single(item.GetForeignKeys(), k => k.PrincipalEntityType.ClrType == typeof(InvoiceLineTypeDefinition));
        Assert.Equal(nameof(InvoiceItem.LineType), Assert.Single(fk.Properties).Name);
        Assert.True(fk.IsRequired);
        Assert.Equal(DeleteBehavior.Restrict, fk.DeleteBehavior);
    }

    [Fact]
    public void DetailsAreOptionalAndKeyedByTheirOwner()
    {
        using var db = Context();
        var tables = db.Model.GetEntityTypes().Select(t => t.GetTableName()).ToHashSet();
        Assert.Contains("InvoiceItems", tables);
        Assert.Contains("InvoiceDetails", tables);
        Assert.Contains("InvoiceItemDetails", tables);
        foreach (var name in new[] { "InvoiceCreditNotes", "InvoiceAdvances", "InvoiceAdvanceDeductions",
            "InvoiceDebitNotes", "InvoiceDebitLines" }) Assert.DoesNotContain(name, tables);
        var header = db.Model.FindEntityType(typeof(InvoiceDetail))!;
        var detail = db.Model.FindEntityType(typeof(InvoiceItemDetail))!;
        Assert.Equal("InvoiceN", Assert.Single(header.FindPrimaryKey()!.Properties).Name);
        Assert.Equal("InvoiceItemN", Assert.Single(detail.FindPrimaryKey()!.Properties).Name);
        var item = db.Model.FindEntityType(typeof(InvoiceItem))!;
        var parent = Assert.Single(item.GetForeignKeys(), k => k.PrincipalEntityType == item);
        Assert.Equal("SourceInvoiceItemN", Assert.Single(parent.Properties).Name);
        Assert.Equal(DeleteBehavior.Restrict, parent.DeleteBehavior);
        Assert.Contains(item.GetIndexes(), index => index.IsUnique && index.GetFilter() == "[LineType] = 3 AND [IsCancelled] = 0");
        Assert.Contains(header.GetIndexes(), index => index.IsUnique && index.GetFilter() == "[PaymentN] IS NOT NULL AND [IsCancelled] = 0");
        Assert.Contains(header.GetIndexes(), index => index.IsUnique && index.GetFilter()!.Contains("[InvoiceTypeN] = 2"));
    }

    [Theory]
    [InlineData(InvoiceLineType.Sale, 1)]
    [InlineData(InvoiceLineType.Advance, 2)]
    [InlineData(InvoiceLineType.AdvanceDeduction, 3)]
    [InlineData(InvoiceLineType.Credit, 4)]
    [InlineData(InvoiceLineType.Debit, 5)]
    [InlineData(InvoiceLineType.AdditionalService, 6)]
    public void PersistedTypesRemainStable(InvoiceLineType type, int id) => Assert.Equal(id, (int)type);

    [Fact]
    public void PreviouslyIssuedLinesCannotBeRepricedOrAppended()
    {
        using var db = Context();
        var source = new Invoice { N = 72, CompanyN = 9, InvoiceTypeN = InvoiceType.Sale,
            Items = [new InvoiceItem { N = 15, TotalAmount = 120m }] };
        db.Attach(source);
        source.Items.Single().TotalAmount = 125m;
        Assert.Contains("immutable", Assert.Throws<InvalidOperationException>(() => db.SaveChanges()).Message);
        db.ChangeTracker.Clear();
        source.Items.Single().TotalAmount = 120m;
        db.Attach(source);
        source.Items.Add(new InvoiceItem { TotalAmount = 0.01m });
        Assert.Contains("append", Assert.Throws<InvalidOperationException>(() => db.SaveChanges()).Message);
    }

    [Theory]
    [InlineData(InvoiceLineType.Debit, 120)]
    [InlineData(InvoiceLineType.Sale, 119.99)]
    [InlineData(InvoiceLineType.Advance, 120)]
    public void InconsistentTypesOrAmountsCannotBeSaved(InvoiceLineType type, decimal total)
    {
        using var db = Context();
        db.Add(new Invoice { InvoiceTypeN = InvoiceType.Sale, CompanyN = 9, NetAmount = 100, VatAmount = 20,
            TotalAmount = 120, Items = [new InvoiceItem { LineType = type, NetAmount = 100, VatAmount = 20, TotalAmount = total }] });
        Assert.Contains("do not match", Assert.Throws<InvalidOperationException>(() => db.SaveChanges()).Message);
    }
}
