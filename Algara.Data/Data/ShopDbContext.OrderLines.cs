using Algara.Data.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Storage;

namespace Algara.Data.Data;

public partial class ShopDbContext
{
    public DbSet<OrderRevision> OrderRevisions => Set<OrderRevision>();

    private static void ConfigureOrderLines(ModelBuilder model)
    {
        model.Entity<OrderRevision>(b =>
        {
            b.HasKey(r => r.N);
            b.Property(r => r.Reason).HasMaxLength(1000);
            b.Property(r => r.ActorId).HasMaxLength(450);
            b.Property(r => r.BeforeTotal).HasPrecision(18, 2);
            b.Property(r => r.AfterTotal).HasPrecision(18, 2);
            b.HasIndex(r => new { r.OrderN, r.N });
            b.HasOne(r => r.Order).WithMany().HasForeignKey(r => r.OrderN).OnDelete(DeleteBehavior.Restrict);
        });
        var order = model.Entity<Order>();
        foreach (var property in new[] { order.Property(o => o.TotalAmount), order.Property(o => o.DeliveryAmount) })
        {
            property.HasDefaultValue(0m).ValueGeneratedOnAddOrUpdate();
            property.Metadata.SetBeforeSaveBehavior(PropertySaveBehavior.Ignore);
            property.Metadata.SetAfterSaveBehavior(PropertySaveBehavior.Ignore);
        }
        model.Entity<OrderItem>(b =>
        {
            b.Property(i => i.ServiceRole).HasMaxLength(40);
            b.HasIndex(i => i.OrderN);
            b.HasIndex(i => new { i.OrderN, i.ServiceRole }).IsUnique()
                .HasFilter("[IsService] = 1 AND [ServiceRole] = N'Stoka.Dostavka'");
            b.ToTable("OrderItems", t =>
            {
                t.UseSqlOutputClause(false);
                t.HasTrigger("TR_OrderItems_OrderTotals");
                t.HasCheckConstraint("CK_OrderItems_Service", "([IsService] = 0 AND [ServiceRole] IS NULL) OR ([IsService] = 1 AND [ServiceRole] IS NOT NULL AND [ServiceRole] IN (N'Stoka.Dostavka',N'Stoka.Montaj',N'Stoka.DrugaUsluga') AND [Quantity] = 1 AND [VariantN] IS NULL AND [ReservedQuantity] = 0 AND [DeductedQuantity] = 0 AND [ReadyQuantity] = 0 AND [IndividualManufacture] = 0 AND [RequiresManufacturing] = 0)");
                t.HasCheckConstraint("CK_OrderItems_Amount", "[Quantity] > 0 AND [UnitPrice] >= 0");
            });
        });
    }

    // The item trigger changes the parent rowversion as well as both totals. Refresh only
    // those generated values, so another SaveChanges in the transaction stays concurrent.
    private List<EntityEntry<Order>> OrdersAffectedByLineChanges()
    {
        var changed = ChangeTracker.Entries<OrderItem>()
            .Where(e => e.State is EntityState.Added or EntityState.Modified or EntityState.Deleted).ToList();
        if (changed.Count == 0) return [];
        var ids = changed.Select(e => e.Entity.OrderN).Concat(changed
            .Where(e => e.State != EntityState.Added).Select(e => e.OriginalValues.GetValue<int>(nameof(OrderItem.OrderN)))).ToHashSet();
        var parents = changed.Select(e => e.Entity.Order).Where(o => o != null).ToHashSet();
        return ChangeTracker.Entries<Order>().Where(e => e.State != EntityState.Deleted &&
            (ids.Contains(e.Entity.N) || parents.Contains(e.Entity))).ToList();
    }

    private static void RefreshGeneratedOrderValues(EntityEntry<Order> entry, PropertyValues values)
    {
        foreach (var name in new[] { nameof(Order.TotalAmount), nameof(Order.DeliveryAmount), nameof(Order.RowVersion) })
        {
            var property = entry.Property(name);
            property.CurrentValue = values[name];
            property.OriginalValue = values[name];
            property.IsModified = false;
        }
    }

    // The parent and item writes share the original SQL timestamp.
    private bool writingOrderMetadata;

    // SQL Server may order item commands before the parent's update. The item trigger
    // would then invalidate that update's original rowversion. Persist parent metadata
    // first using an isolated tracker in the SAME transaction; all item/stock/audit
    // writes still commit together, and EF retains its normal concurrency predicate.
    private ShopDbContext? OrderMetadataWriter(List<EntityEntry<Order>> affected, out List<(EntityEntry<Order> Entry, Order Copy, PropertyValues Original, string[] Modified)> pending)
    {
        pending = [];
        if (!Database.IsSqlServer()) return null;
        foreach (var entry in affected.Where(e => e.State == EntityState.Modified).OrderBy(e => e.Entity.N))
        {
            var modified = entry.Properties.Where(p => p.IsModified && p.Metadata.GetAfterSaveBehavior() != PropertySaveBehavior.Ignore)
                .Select(p => p.Metadata.Name).ToArray();
            if (modified.Length > 0) pending.Add((entry, (Order)entry.CurrentValues.ToObject(), entry.OriginalValues.Clone(), modified));
        }
        if (pending.Count == 0) return null;
        var writer = new ShopDbContext(new DbContextOptionsBuilder<ShopDbContext>().UseSqlServer(Database.GetDbConnection()).Options);
        writer.writingOrderMetadata = true;
        writer.Database.SetCommandTimeout(Database.GetCommandTimeout());
        foreach (var update in pending)
        {
            var entry = writer.Attach(update.Copy);
            entry.OriginalValues.SetValues(update.Original.ToObject());
            foreach (var name in update.Modified) entry.Property(name).IsModified = true;
        }
        return writer;
    }

    private static void AcceptOrderMetadata(List<(EntityEntry<Order> Entry, Order Copy, PropertyValues Original, string[] Modified)> pending)
    {
        foreach (var update in pending)
        {
            update.Entry.CurrentValues.SetValues(update.Copy);
            update.Entry.OriginalValues.SetValues(update.Copy);
            update.Entry.State = EntityState.Unchanged;
        }
    }

    private static void RestoreUnacceptedOrderMetadata(List<(EntityEntry<Order> Entry, Order Copy, PropertyValues Original, string[] Modified)> pending)
    {
        foreach (var update in pending)
        {
            update.Entry.OriginalValues.SetValues(update.Original);
            foreach (var name in update.Modified) update.Entry.Property(name).IsModified = true;
        }
    }
}
