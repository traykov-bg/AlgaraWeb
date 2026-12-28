using Algara.Data.Data;
using Algara.Data.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;

namespace Algara.UnitTests.Models;

public sealed class DocumentRegistersTests
{
    private static ShopDbContext Context() =>
        new(new DbContextOptionsBuilder<ShopDbContext>().UseSqlServer().Options);

    [Fact]
    public void OwnCompanyStartsUnassignedAndChangesAreVersioned()
    {
        using var db = Context();
        var type = db.GetService<IDesignTimeModel>().Model.FindEntityType(typeof(OwnCompanyRegister))!;
        var seed = Assert.Single(type.GetSeedData());
        Assert.Equal(OwnCompanyRegister.SingletonN, seed[nameof(OwnCompanyRegister.N)]);
        Assert.False(seed.TryGetValue(nameof(OwnCompanyRegister.CompanyN), out var company) && company != null);
        Assert.Equal("[N] = 1", Assert.Single(type.GetCheckConstraints()).Sql);
        Assert.Equal(ValueGenerated.Never, Assert.Single(type.FindPrimaryKey()!.Properties).ValueGenerated);
        var fk = Assert.Single(type.GetForeignKeys());
        Assert.Equal(typeof(Partner), fk.PrincipalEntityType.ClrType);
        Assert.False(fk.IsRequired);
        Assert.Equal(DeleteBehavior.Restrict, fk.DeleteBehavior);
        var version = type.FindProperty(nameof(OwnCompanyRegister.RowVersion))!;
        Assert.True(version.IsConcurrencyToken);
        Assert.Equal(ValueGenerated.OnAddOrUpdate, version.ValueGenerated);
    }

    [Fact]
    public void StoresDefaultToAnIncludedWarehouseWithoutReplacingAnExplicitExclusion()
    {
        using var db = Context();
        var type = db.GetService<IDesignTimeModel>().Model.FindEntityType(typeof(Store))!;
        var kind = type.FindProperty(nameof(Store.StoreType))!;
        var include = type.FindProperty(nameof(Store.IncludeInAvailability))!;
        Assert.Equal(StoreType.Warehouse, kind.GetDefaultValue());
        Assert.Equal(StoreType.Warehouse, kind.Sentinel);
        Assert.True((bool)include.GetDefaultValue()!);
        Assert.True((bool)include.Sentinel!);
        Assert.True(kind.IsConcurrencyToken && include.IsConcurrencyToken);
        Assert.Equal("[StoreType] IN (1, 2, 3)", Assert.Single(type.GetCheckConstraints()).Sql);
    }

    [Theory]
    [InlineData(typeof(Store), typeof(Partner), nameof(Store.N))]
    [InlineData(typeof(DocumentNumber), typeof(Store), nameof(DocumentNumber.StoreN))]
    public void OneStorePerPartnerSiteAndOneCounterRowPerStore(Type dependent, Type owner, string key)
    {
        using var db = Context();
        var type = db.GetService<IDesignTimeModel>().Model.FindEntityType(dependent)!;
        var property = Assert.Single(type.FindPrimaryKey()!.Properties);
        Assert.Equal(key, property.Name);
        Assert.Equal(ValueGenerated.Never, property.ValueGenerated);
        var fk = Assert.Single(type.GetForeignKeys());
        Assert.Equal(property, Assert.Single(fk.Properties));
        Assert.Equal(owner, fk.PrincipalEntityType.ClrType);
        Assert.True(fk.IsUnique);
        Assert.Equal(DeleteBehavior.Restrict, fk.DeleteBehavior);
        Assert.Null(type.FindProperty("CompanyN"));
        Assert.Empty(type.GetSeedData());
    }

    [Fact]
    public void DocumentTypesHaveOneStableEntryPerKindAndNoDirectionColumn()
    {
        using var db = Context();
        var model = db.GetService<IDesignTimeModel>().Model;
        var catalog = model.FindEntityType(typeof(DocumentType))!;
        Assert.Equal(new[] { "N", "Name" }, catalog.GetProperties().Select(p => p.Name).Order());
        var rows = catalog.GetSeedData().ToDictionary(
            row => (int)row[nameof(DocumentType.N)]!,
            row => (string)row[nameof(DocumentType.Name)]!);
        Assert.Equal(new[] { 1, 2, 5, 7, 8, 9, 11, 12 }, rows.Keys.Order());
        Assert.Equal("Изписване по поръчка", rows[DocumentType.OrderIssue]);
        Assert.Equal("Стокова разписка", rows[DocumentType.Receipt]);
        Assert.Equal("Кредитна разписка", rows[DocumentType.Credit]);
        Assert.Equal("Прехвърляне", rows[DocumentType.Transfer]);
        Assert.Equal("Инвентаризация", rows[DocumentType.Inventory]);
        Assert.Equal(new[] { 1, 2, 5, 7, 11 },
            rows.Keys.Where(n => DocumentType.SupportsDirection(n, DocumentDirection.Incoming)).Order());
        Assert.Equal(new[] { 1, 2, 5, 8, 9 },
            rows.Keys.Where(n => DocumentType.SupportsDirection(n, DocumentDirection.Outgoing)).Order());
        Assert.False(DocumentType.SupportsDirection(DocumentType.Receipt, (DocumentDirection)0));
        Assert.False(DocumentType.SupportsDirection(3, DocumentDirection.Incoming));
        var counters = model.FindEntityType(typeof(DocumentNumber))!;
        Assert.True(counters.FindProperty(nameof(DocumentNumber.InNumber))!.IsConcurrencyToken);
        Assert.True(counters.FindProperty(nameof(DocumentNumber.OutNumber))!.IsConcurrencyToken);
    }

    [Theory]
    [InlineData(DocumentType.Receipt, DocumentDirection.Outgoing, "Стокова разписка", "Стокова разписка")]
    [InlineData(DocumentType.Receipt, DocumentDirection.Incoming, "Стокова разписка", "Доставка")]
    [InlineData(DocumentType.Credit, DocumentDirection.Outgoing, "Кредитна разписка", "Кредитна разписка")]
    [InlineData(DocumentType.Credit, DocumentDirection.Incoming, "Кредитна разписка", "Връщане към доставчик")]
    [InlineData(DocumentType.Transfer, DocumentDirection.Outgoing, "Прехвърляне", "Прехвърляне от склад")]
    [InlineData(DocumentType.Transfer, DocumentDirection.Incoming, "Прехвърляне", "Прехвърляне в склад")]
    [InlineData(DocumentType.Inventory, DocumentDirection.Incoming, "Инвентаризация", "Инвентаризация")]
    public void DisplayNameUsesTheDocumentDirection(int type, DocumentDirection direction, string name, string expected) =>
        Assert.Equal(expected, DocumentType.DisplayName(type, direction, name));

    [Fact]
    public void InvoiceSeriesAreScopedToTheCompanyAndSharedAcrossTypes()
    {
        using var db = Context();
        var model = db.GetService<IDesignTimeModel>().Model;
        var counters = model.FindEntityType(typeof(InvoiceNumber))!;
        Assert.Equal(new[] { "CompanyN", "N" }, counters.FindPrimaryKey()!.Properties.Select(p => p.Name));
        Assert.Empty(counters.GetSeedData());
        var fk = Assert.Single(counters.GetForeignKeys());
        Assert.Equal(nameof(InvoiceNumber.CompanyN), Assert.Single(fk.Properties).Name);
        Assert.Equal(typeof(Partner), fk.PrincipalEntityType.ClrType);
        Assert.Equal(DeleteBehavior.Restrict, fk.DeleteBehavior);
        Assert.True(counters.FindProperty(nameof(InvoiceNumber.LastNumber))!.IsConcurrencyToken);
        Assert.Equal(9_999_999_999L, InvoiceNumber.MaxIssuedNumber);

        var catalog = model.FindEntityType(typeof(InvoiceType))!;
        Assert.Equal(new[] { "N", "Name" }, catalog.GetProperties().Select(p => p.Name).Order());
        var types = catalog.GetSeedData().Select(row => (int)row["N"]!).Order().ToList();
        Assert.Equal(new[] { 1, 2, 3, 4, 5, 6 }, types);
        Assert.Equal(new int?[] { 1, 1, 1, 1, 2, 3 }, types.Select(n => InvoiceNumber.SeriesFor(n, DocumentDirection.Outgoing)));
        Assert.Equal(new int?[] { 4, 4, 4, null, null, null }, types.Select(n => InvoiceNumber.SeriesFor(n, DocumentDirection.Incoming)));
        Assert.Equal(new[] { 1, 2, 3, 4 }, InvoiceNumber.Series);
        Assert.Null(InvoiceNumber.SeriesFor(7, DocumentDirection.Incoming));
        Assert.Null(InvoiceNumber.SeriesFor(InvoiceType.Sale, (DocumentDirection)0));
    }

    [Fact]
    public void SupplierNumbersAreUniqueWithinSupplierAndKindAndSeparateFromCompanyCounters()
    {
        using var db = Context();
        var invoice = db.GetService<IDesignTimeModel>().Model.FindEntityType(typeof(Invoice))!;
        Assert.False((bool)invoice.FindProperty(nameof(Invoice.IsSupplierNumber))!.GetDefaultValue()!);
        var numbers = invoice.GetIndexes().Where(i => i.IsUnique && i.Properties.Any(p => p.Name == nameof(Invoice.Number)));
        var allocated = Assert.Single(numbers, i => i.GetFilter() == "[IsSupplierNumber] = 0");
        var supplier = Assert.Single(numbers, i => i.GetFilter() == "[IsSupplierNumber] = 1");
        Assert.Equal(new[] { "CompanyN", "InvoiceNumberN", "Number" }, allocated.Properties.Select(p => p.Name));
        Assert.Equal(new[] { "CompanyN", "PartnerN", "InvoiceTypeN", "Number" }, supplier.Properties.Select(p => p.Name));
        Assert.All(numbers, i => Assert.NotNull(i.GetFilter()));
    }

    [Fact]
    public void SupplierDebitsCannotIncreaseACustomerBalance()
    {
        using var db = Context();
        var order = new Order { N = 5 };
        db.Attach(order);
        order.DebitedAmount = 12m;
        db.Add(new Invoice
        {
            CompanyN = 9, PartnerN = 8, InvoiceTypeN = InvoiceType.Debit,
            Direction = DocumentDirection.Incoming, InvoiceNumberN = InvoiceNumber.Received,
            NetAmount = 10, VatAmount = 2, TotalAmount = 12,
            Items = [new InvoiceItem { LineType = InvoiceLineType.AdditionalService, Quantity = 1, IsService = true,
                UnitPrice = 10, NetAmount = 10, VatAmount = 2, TotalAmount = 12 }]
        });
        Assert.Contains("requires a debit note", Assert.Throws<InvalidOperationException>(() => db.SaveChanges()).Message);
    }

    [Theory]
    [InlineData(InvoiceType.Sale, InvoiceLineType.Sale, 120, 119, null)]
    [InlineData(InvoiceType.Sale, InvoiceLineType.Sale, 120, 120, 7)]
    [InlineData(InvoiceType.Credit, InvoiceLineType.Credit, 120, 120, null)]
    [InlineData(InvoiceType.Credit, InvoiceLineType.AdvanceDeduction, -120, -120, null)]
    [InlineData(InvoiceType.Debit, InvoiceLineType.AdditionalService, -120, -120, null)]
    public void IncomingLinesMustMatchTheTypeAndAmountWithoutCustomerLinks(
        int type, InvoiceLineType line, int total, int lineTotal, int? receipt)
    {
        using var db = Context();
        db.Add(new Invoice
        {
            CompanyN = 9, PartnerN = 8, InvoiceTypeN = type, Direction = DocumentDirection.Incoming,
            InvoiceNumberN = InvoiceNumber.Received, NetAmount = total, TotalAmount = total,
            Items = [new InvoiceItem { LineType = line, NetAmount = lineTotal, TotalAmount = lineTotal, ReceiptDocumentN = receipt }]
        });
        Assert.Contains("do not match", Assert.Throws<InvalidOperationException>(() => db.SaveChanges()).Message);
    }

    [Fact]
    public void CustomerCorrectionsOnlyReadOutgoingInvoices()
    {
        using var db = Context();
        Assert.Contains("[Direction] = 2", db.InvoiceCreditNotes.ToQueryString());
        Assert.Contains("[Direction] = 2", db.InvoiceDebitNotes.ToQueryString());
        Assert.Contains("[Direction] = 2", db.InvoiceDebitLines.ToQueryString());
    }

    [Fact]
    public async Task AllocationRequiresAnExplicitPostingTransactionEvenForSupplierNumbers()
    {
        await using var db = Context();
        var allocator = new DocumentNumberAllocator(db);
        await Assert.ThrowsAsync<InvalidOperationException>(() => allocator.AllocateDocumentAsync(1, DocumentType.Receipt, DocumentDirection.Outgoing));
        await Assert.ThrowsAsync<InvalidOperationException>(() => allocator.AllocateDocumentAsync(1, DocumentType.Receipt, DocumentDirection.Incoming, "00042"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => allocator.AllocateInvoiceAsync(1, InvoiceType.Sale, DocumentDirection.Outgoing));
        await Assert.ThrowsAsync<InvalidOperationException>(() => allocator.AllocateInvoiceAsync(1, InvoiceType.Sale, DocumentDirection.Incoming, "00042"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => allocator.AllocateTransferAsync(1, 2));
    }
}
