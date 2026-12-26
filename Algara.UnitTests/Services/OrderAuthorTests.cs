using Algara.Data.Data;
using Algara.Data.Models;
using Algara.Web.Services.Payments;
using Microsoft.EntityFrameworkCore;

namespace Algara.UnitTests.Services;

public sealed class OrderAuthorTests
{
    private static readonly DateTime Created = new(2026, 12, 26, 18, 30, 0, DateTimeKind.Utc);

    [Theory]
    [InlineData("guest", "verified-owner")]
    [InlineData("customer", "system")]
    [InlineData("staff", "second-staff")]
    public void TheFirstChangeDoesNotReplaceTheOriginalAuthor(string creator, string editor)
    {
        var order = new Order { CreateById = creator, CreatedAt = Created };
        Assert.Null(order.UpdateById);
        Assert.Null(order.UpdatedAt);

        order.RecordUpdate(editor, Created.AddMinutes(15));

        Assert.Equal(creator, order.CreateById);
        Assert.Equal(Created, order.CreatedAt);
        Assert.Equal(editor, order.UpdateById);
        Assert.Equal(Created.AddMinutes(15), order.UpdatedAt);
    }

    [Fact]
    public void AChangeWithoutAnActorCannotOverwriteAnExistingEdit()
    {
        var order = new Order { CreatedByStaffId = "original-staff", CreateById = "splitter" };
        order.RecordUpdate("editor", Created);

        Assert.Throws<ArgumentException>(() => order.RecordUpdate(" ", Created.AddHours(1)));

        Assert.Equal("original-staff", order.CreatedByStaffId);
        Assert.Equal("splitter", order.CreateById);
        Assert.Equal("editor", order.UpdateById);
        Assert.Equal(Created, order.UpdatedAt);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PaymentsRetainTheOrderAuditAndRequireAConcurrencyCheckedWrite(bool previouslyEdited)
    {
        using var db = new ShopDbContext(new DbContextOptionsBuilder<ShopDbContext>().UseSqlServer().Options);
        var order = new Order
        {
            N = 14, Status = OrderStatus.Confirmed, RowVersion = [1, 2, 3, 4, 5, 6, 7, 8],
            CreateById = "creator", CreatedAt = Created
        };
        if (previouslyEdited) order.RecordUpdate("editor", Created.AddMinutes(10));
        var entry = db.Orders.Attach(order);

        PaymentService.AdvanceOrderVersion(entry);
        db.ChangeTracker.DetectChanges();

        var changed = Assert.Single(entry.Properties, p => p.IsModified);
        Assert.Equal(nameof(Order.Status), changed.Metadata.Name);
        Assert.Equal(changed.OriginalValue, changed.CurrentValue);
        Assert.True(entry.Property(o => o.RowVersion).Metadata.IsConcurrencyToken);
        Assert.Equal(order.RowVersion, entry.Property(o => o.RowVersion).OriginalValue);
        Assert.Equal("creator", order.CreateById);
        Assert.Equal(previouslyEdited ? "editor" : null, order.UpdateById);
        Assert.Equal(previouslyEdited ? Created.AddMinutes(10) : (DateTime?)null, order.UpdatedAt);
    }
}
