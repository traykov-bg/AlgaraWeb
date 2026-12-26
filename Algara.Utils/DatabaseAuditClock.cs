using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata;

namespace Algara.Utils;

/// <summary>
/// Store one SQL Server timestamp with its original offset. The UTC properties already
/// used in LINQ and for elapsed time are read-only projections of that same value.
/// </summary>
public static class DatabaseAuditClock
{
    private const string Now = "SYSDATETIMEOFFSET()";
    private const string ReadTime = "SELECT SYSDATETIMEOFFSET() AS [Value]";
    private static readonly string[] Created = ["CreatedAt", "OccurredAt", "RecordedAt", "UploadedAt", "At"];

    public static void Configure(ModelBuilder model, Type utcDatesWithoutSuffix)
    {
        foreach (var type in model.Model.GetEntityTypes().ToArray())
        {
            var entity = model.Entity(type.ClrType);
            foreach (var name in Created.Append("UpdatedAt"))
            {
                var column = name + "Utc";
                var utcName = type.ClrType == utcDatesWithoutSuffix ? name : column;
                var utc = type.FindProperty(utcName);
                if (utc == null) continue;
                var stamp = entity.Property(utc.IsNullable ? typeof(DateTimeOffset?) : typeof(DateTimeOffset), "Server" + name)
                    .HasColumnName(name).HasColumnType("datetimeoffset(7)");
                if (!utc.IsNullable) stamp.HasDefaultValueSql(Now);
                if (name != "UpdatedAt") stamp.Metadata.SetAfterSaveBehavior(PropertySaveBehavior.Ignore);
                entity.Property(utcName).HasColumnName(column)
                    .HasComputedColumnSql($"CONVERT(datetime2(7), SWITCHOFFSET([{name}], '+00:00'))");
            }

            // Existing local dates in the catalog, users and login sessions have no UTC consumer.
            if (type.ClrType != utcDatesWithoutSuffix && type.FindProperty("CreatedAt")?.ClrType == typeof(DateTime))
            {
                var created = entity.Property<DateTime>("CreatedAt")
                    .HasConversion(value => new DateTimeOffset(DateTime.SpecifyKind(value, DateTimeKind.Utc)),
                        value => value.DateTime)
                    .HasColumnType("datetimeoffset(7)").HasDefaultValueSql(Now);
                created.Metadata.SetBeforeSaveBehavior(PropertySaveBehavior.Ignore);
                created.Metadata.SetAfterSaveBehavior(PropertySaveBehavior.Ignore);
            }
        }
    }

    private static IEnumerable<PropertyEntry> Pending(DbContext db)
    {
        if (db.Database.ProviderName != "Microsoft.EntityFrameworkCore.SqlServer") yield break;
        foreach (var entry in db.ChangeTracker.Entries())
        {
            if (entry.State == EntityState.Added)
            {
                foreach (var name in Created)
                    if (entry.Metadata.FindProperty("Server" + name) != null)
                        yield return entry.Property("Server" + name);
                if (entry.Metadata.FindProperty("ServerUpdatedAt") is { IsNullable: false })
                    yield return entry.Property("ServerUpdatedAt");
            }
            else if (entry.State is EntityState.Modified or EntityState.Unchanged &&
                     entry.Metadata.FindProperty("ServerUpdatedAt") != null)
            {
                // A second line edit by the same person can change only the in-memory
                // UpdatedAt marker. EF ignores that computed property when detecting writes.
                // Conversely, the payment lock touches Status without changing its value.
                var marker = entry.Property(entry.Metadata.FindProperty("UpdatedAtUtc") != null
                    ? "UpdatedAtUtc" : "UpdatedAt");
                if (!Equals(marker.OriginalValue, marker.CurrentValue) ||
                    entry.Properties.Any(p => p.IsModified && !Equals(p.OriginalValue, p.CurrentValue)))
                    yield return entry.Property("ServerUpdatedAt");
            }
        }
    }

    public static void Stamp(DbContext db)
    {
        var pending = Pending(db).ToList();
        if (pending.Count == 0) return;
        var now = db.Database.SqlQueryRaw<DateTimeOffset>(ReadTime).Single();
        foreach (var property in pending) property.CurrentValue = now;
    }

    public static async Task StampAsync(DbContext db, CancellationToken ct)
    {
        var pending = Pending(db).ToList();
        if (pending.Count == 0) return;
        var now = await db.Database.SqlQueryRaw<DateTimeOffset>(ReadTime).SingleAsync(ct);
        foreach (var property in pending) property.CurrentValue = now;
    }
}
