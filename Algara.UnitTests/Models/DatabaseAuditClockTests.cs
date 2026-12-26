using Algara.Data.Data;
using Algara.Data.Models;
using Algara.Identity.Data;
using Algara.Identity.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;

namespace Algara.UnitTests.Models;

public sealed class DatabaseAuditClockTests
{
    private static ShopDbContext Shop() =>
        new(new DbContextOptionsBuilder<ShopDbContext>().UseSqlServer().Options);

    private static IdentityDbContext Identity() =>
        new(new DbContextOptionsBuilder<IdentityDbContext>().UseSqlServer().Options);

    private static IEntityType Entity(DbContext db, Type type) =>
        db.GetService<IDesignTimeModel>().Model.FindEntityType(type)!;

    private static IProperty Column(IEntityType entity, string name)
    {
        var table = StoreObjectIdentifier.Table(entity.GetTableName()!, entity.GetSchema());
        return Assert.Single(entity.GetProperties(), p => p.GetColumnName(table) == name);
    }

    private static void AssertServerTime(IEntityType entity, string column, string readProperty, bool optional = false)
    {
        var stamp = Column(entity, column);
        Assert.Equal(optional ? typeof(DateTimeOffset?) : typeof(DateTimeOffset), stamp.ClrType);
        Assert.Equal("datetimeoffset(7)", stamp.GetColumnType());
        Assert.Null(stamp.GetComputedColumnSql());
        Assert.Equal(optional ? null : "SYSDATETIMEOFFSET()", stamp.GetDefaultValueSql());
        if (column != "UpdatedAt") Assert.Equal(PropertySaveBehavior.Ignore, stamp.GetAfterSaveBehavior());

        // The application keeps querying UTC, but there must be only one writable timestamp.
        var utc = Column(entity, column + "Utc");
        Assert.Equal(readProperty, utc.Name);
        Assert.Equal(optional ? typeof(DateTime?) : typeof(DateTime), utc.ClrType);
        Assert.Equal($"CONVERT(datetime2(7), SWITCHOFFSET([{column}], '+00:00'))", utc.GetComputedColumnSql());
        Assert.Equal(ValueGenerated.OnAddOrUpdate, utc.ValueGenerated);
        Assert.Equal(PropertySaveBehavior.Ignore, utc.GetBeforeSaveBehavior());
        Assert.Equal(PropertySaveBehavior.Ignore, utc.GetAfterSaveBehavior());
    }

    [Theory]
    [InlineData(typeof(Order), "Orders", nameof(Order.CreateById), nameof(Order.CreatedAt), nameof(Order.UpdatedAt))]
    [InlineData(typeof(Document), "Documents", nameof(Document.CreatedById), nameof(Document.CreatedAtUtc), nameof(Document.UpdatedAtUtc))]
    [InlineData(typeof(Invoice), "Invoices", nameof(Invoice.ActorId), nameof(Invoice.CreatedAtUtc), nameof(Invoice.UpdatedAtUtc))]
    public void CommercialRecordsUseTheSamePhysicalAuditColumns(
        Type type, string table, string author, string creation, string update)
    {
        using var db = Shop();
        var entity = Entity(db, type);
        Assert.Equal(table, entity.GetTableName());
        AssertServerTime(entity, "CreatedAt", creation);
        AssertServerTime(entity, "UpdatedAt", update, optional: true);
        Assert.Equal(author, Column(entity, "CreateById").Name);
        var editor = Column(entity, "UpdateById");
        Assert.Equal("UpdateById", editor.Name);
        Assert.True(editor.IsNullable);
        Assert.Null(editor.GetDefaultValueSql());
    }

    [Theory]
    [InlineData(typeof(Product))]
    [InlineData(typeof(Category))]
    [InlineData(typeof(SubCategory))]
    [InlineData(typeof(Promotion))]
    [InlineData(typeof(HeroSlide))]
    [InlineData(typeof(ApplicationUser))]
    [InlineData(typeof(UserSession))]
    public void LocalCreationDatesUseTheDatabaseClockWithoutInventingUtcColumns(Type type)
    {
        using DbContext db = type == typeof(ApplicationUser) || type == typeof(UserSession) ? Identity() : Shop();
        var entity = Entity(db, type);
        var created = Column(entity, "CreatedAt");
        Assert.Equal("datetimeoffset(7)", created.GetColumnType());
        Assert.Equal("SYSDATETIMEOFFSET()", created.GetDefaultValueSql());
        Assert.Equal(PropertySaveBehavior.Ignore, created.GetBeforeSaveBehavior());
        Assert.Equal(PropertySaveBehavior.Ignore, created.GetAfterSaveBehavior());
        var table = StoreObjectIdentifier.Table(entity.GetTableName()!, entity.GetSchema());
        Assert.DoesNotContain(entity.GetProperties(), p => p.GetColumnName(table) == "CreatedAtUtc");

        var fromServer = new DateTimeOffset(2026, 8, 1, 0, 15, 0, TimeSpan.FromHours(3));
        var converter = created.GetTypeMapping().Converter;
        Assert.NotNull(converter);
        Assert.Equal(fromServer.DateTime, Assert.IsType<DateTime>(converter.ConvertFromProvider(fromServer)));
    }

    [Fact]
    public void IdentityAddressesExposeUtcUnderTheirOriginalPropertyNames()
    {
        using var db = Identity();
        var address = Entity(db, typeof(UserAddress));
        AssertServerTime(address, "CreatedAt", nameof(UserAddress.CreatedAt));
        AssertServerTime(address, "UpdatedAt", nameof(UserAddress.UpdatedAt), optional: true);
        AssertServerTime(Entity(db, typeof(AccessAuditEvent)), "OccurredAt", nameof(AccessAuditEvent.OccurredAtUtc));
        AssertServerTime(Entity(db, typeof(AccountEmailToken)), "CreatedAt", nameof(AccountEmailToken.CreatedAtUtc));
        AssertServerTime(Entity(db, typeof(EmailOutboxMessage)), "CreatedAt", nameof(EmailOutboxMessage.CreatedAtUtc));
    }

    [Theory]
    [InlineData(typeof(FurnitureInquiry), "CreatedAt")]
    [InlineData(typeof(FurnitureInquiry), "UpdatedAt")]
    [InlineData(typeof(InquiryEvent), "At")]
    [InlineData(typeof(InquiryOffer), "At")]
    [InlineData(typeof(OrderEvent), "OccurredAt")]
    [InlineData(typeof(DocumentHistory), "CreatedAt")]
    [InlineData(typeof(InvoiceHistory), "CreatedAt")]
    [InlineData(typeof(OrderPayment), "RecordedAt")]
    [InlineData(typeof(StandalonePayment), "RecordedAt")]
    [InlineData(typeof(SupplierPayment), "CreatedAt")]
    [InlineData(typeof(OrderPaymentDocument), "UploadedAt")]
    public void HistoryAndPaymentQueriesUseTheUtcProjectionOfTheStoredOffset(Type type, string column)
    {
        using var db = Shop();
        AssertServerTime(Entity(db, type), column, column + "Utc");
    }

    [Fact]
    public void ExistingOrderAndAddressQueriesReadTheProjectedUtcInstants()
    {
        using var shop = Shop();
        using var identity = Identity();
        foreach (var sql in new[]
        {
            shop.Orders.Select(o => new { o.CreatedAt, o.UpdatedAt }).ToQueryString(),
            identity.UsersAddresses.Select(a => new { a.CreatedAt, a.UpdatedAt }).ToQueryString()
        })
        {
            Assert.Contains("[CreatedAtUtc]", sql);
            Assert.Contains("[UpdatedAtUtc]", sql);
        }
    }

    [Fact]
    public void ExpirationsAndBusinessDatesRemainIndependentOfTheAuditClock()
    {
        using var shop = Shop();
        using var identity = Identity();
        foreach (var property in new[]
        {
            Column(Entity(shop, typeof(Order)), nameof(Order.ExpiresAtUtc)),
            Column(Entity(shop, typeof(CustomerAssistanceSession)), nameof(CustomerAssistanceSession.ExpiresAtUtc)),
            Column(Entity(identity, typeof(AccountEmailToken)), nameof(AccountEmailToken.ExpiresAtUtc)),
            Column(Entity(identity, typeof(ExternalLoginGrant)), nameof(ExternalLoginGrant.ExpiresAtUtc)),
            Column(Entity(shop, typeof(Document)), nameof(Document.DocumentDate)),
            Column(Entity(shop, typeof(Invoice)), nameof(Invoice.InvoiceDate)),
            Column(Entity(shop, typeof(Invoice)), nameof(Invoice.TaxDate)),
            Column(Entity(shop, typeof(Invoice)), nameof(Invoice.DueOn)),
            Column(Entity(shop, typeof(OrderPayment)), nameof(OrderPayment.PaidOn))
        })
        {
            Assert.Equal(ValueGenerated.Never, property.ValueGenerated);
            Assert.Null(property.GetComputedColumnSql());
            Assert.Null(property.GetDefaultValueSql());
            Assert.DoesNotContain("datetimeoffset", property.GetColumnType()!);
        }
    }
}
