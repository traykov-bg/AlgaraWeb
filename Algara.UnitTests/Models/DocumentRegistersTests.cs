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
    public void CreditAndSaleUseTheSameOutgoingCounterAndTransferUsesBothDirections()
    {
        using var db = Context();
        var model = db.GetService<IDesignTimeModel>().Model;
        var rows = model.FindEntityType(typeof(DocumentType))!.GetSeedData().ToDictionary(
            row => (int)row[nameof(DocumentType.N)]!,
            row => (DocumentDirection)row[nameof(DocumentType.Direction)]!);
        Assert.Equal(new[] { 1, 2, 4, DocumentType.TransferOut, 8, 10 },
            rows.Where(r => r.Value == DocumentDirection.Outgoing).Select(r => r.Key).Order());
        Assert.Equal(new[] { DocumentType.Delivery, DocumentType.TransferIn, 7, 9, 11 },
            rows.Where(r => r.Value == DocumentDirection.Incoming).Select(r => r.Key).Order());
        var counters = model.FindEntityType(typeof(DocumentNumber))!;
        Assert.True(counters.FindProperty(nameof(DocumentNumber.InNumber))!.IsConcurrencyToken);
        Assert.True(counters.FindProperty(nameof(DocumentNumber.OutNumber))!.IsConcurrencyToken);
    }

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

        var types = model.FindEntityType(typeof(InvoiceType))!.GetSeedData().OrderBy(row => row["N"]).ToList();
        var series = types.Select(row => (int)row[nameof(InvoiceType.InvoiceNumberN)]!).ToList();
        Assert.Equal(new[] { 1, 1, 1, 1, 2, 3, 4, 4, 4 }, series);
        Assert.Equal(InvoiceNumber.Series, series.Distinct());
        foreach (var type in types)
        {
            var received = (int)type[nameof(InvoiceType.InvoiceNumberN)]! == InvoiceNumber.Received;
            Assert.Equal(received ? DocumentDirection.Incoming : DocumentDirection.Outgoing, type["Direction"]);
        }
    }

    [Fact]
    public async Task AllocationRequiresAnExplicitPostingTransactionEvenForSupplierNumbers()
    {
        await using var db = Context();
        var allocator = new DocumentNumberAllocator(db);
        await Assert.ThrowsAsync<InvalidOperationException>(() => allocator.AllocateDocumentAsync(1, 1));
        await Assert.ThrowsAsync<InvalidOperationException>(() => allocator.AllocateDocumentAsync(1, 3, "00042"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => allocator.AllocateInvoiceAsync(1, 1));
        await Assert.ThrowsAsync<InvalidOperationException>(() => allocator.AllocateInvoiceAsync(1, 7, "00042"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => allocator.AllocateTransferAsync(1, 2));
    }
}
