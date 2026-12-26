using Microsoft.EntityFrameworkCore.Migrations;

namespace Algara.Web.Migrations;

// Shared by the two clock migrations. Keep these rules stable for future upgrades.
internal static class DatabaseAuditV1
{
    internal enum Source { Utc, Local, Order, Address }
    internal sealed record Stamp(string Table, string Name = "CreatedAt", Source Original = Source.Utc,
        bool Nullable = false, bool PreviouslyRequired = false);

    // Names come exclusively from the migration, never from user input. A separate
    // batch also allows the script to be generated with EF's idempotent guards.
    internal static void Batch(MigrationBuilder m, string sql) =>
        m.Sql($"EXEC(N'{sql.Replace("'", "''")}');");

    internal static void Upgrade(MigrationBuilder m, Stamp field)
    {
        var (table, name, source, nullable, _) = field;
        var utc = name + "Utc";
        if (source == Source.Utc) m.RenameColumn(name: utc, table: table, newName: name);

        // Converting datetime2 to datetimeoffset initially assigns +00:00. Translate
        // old instants using the historical Sofia offset, including daylight saving.
        m.AlterColumn<DateTimeOffset>(name, table, type: "datetimeoffset(7)", nullable: nullable,
            defaultValueSql: nullable ? null : "SYSDATETIMEOFFSET()", oldClrType: typeof(DateTime),
            oldType: "datetime2", oldNullable: nullable && !field.PreviouslyRequired);
        var instant = $"[{name}] AT TIME ZONE 'FLE Standard Time'";
        var wall = $"CONVERT(datetime2(7), [{name}]) AT TIME ZONE 'FLE Standard Time'";
        var value = source switch
        {
            Source.Local => wall,
            Source.Order => $"CASE WHEN [SubmissionId] IS NOT NULL OR EXISTS (SELECT 1 FROM [OrderEvents] e WHERE e.OrderN = [Orders].[N] AND e.OccurredAtUtc = CONVERT(datetime2(7), [Orders].[{name}])) THEN {instant} ELSE {wall} END",
            _ => instant
        };
        Batch(m, $"UPDATE [{table}] SET [{name}] = {value} WHERE [{name}] IS NOT NULL;");
        if (source != Source.Local) ProjectUtc(m, field);
    }

    internal static void ProjectUtc(MigrationBuilder m, Stamp field) =>
        m.AddColumn<DateTime>(field.Name + "Utc", field.Table, type: "datetime2", nullable: field.Nullable,
            computedColumnSql: $"CONVERT(datetime2(7), SWITCHOFFSET([{field.Name}], '+00:00'))");

    internal static void Downgrade(MigrationBuilder m, Stamp field)
    {
        var (table, name, source, nullable, required) = field;
        var utc = name + "Utc";
        if (source != Source.Local)
        {
            m.DropColumn(utc, table);
            var filter = source == Source.Order
                ? $" AND ([SubmissionId] IS NOT NULL OR EXISTS (SELECT 1 FROM [OrderEvents] e WHERE e.OrderN = [Orders].[N] AND e.OccurredAtUtc = CONVERT(datetime2(7), SWITCHOFFSET([Orders].[{name}], '+00:00'))))"
                : "";
            Batch(m, $"UPDATE [{table}] SET [{name}] = SWITCHOFFSET([{name}], '+00:00') WHERE [{name}] IS NOT NULL{filter};");
        }
        if (required)
            Batch(m, $"UPDATE [{table}] SET [{name}] = SWITCHOFFSET([CreatedAt], '+00:00') WHERE [{name}] IS NULL;");
        m.AlterColumn<DateTime>(name, table, type: "datetime2", nullable: nullable && !required,
            oldClrType: typeof(DateTimeOffset), oldType: "datetimeoffset(7)", oldNullable: nullable,
            oldDefaultValueSql: nullable ? null : "SYSDATETIMEOFFSET()");
        if (source == Source.Utc) m.RenameColumn(name: name, table: table, newName: utc);
    }

    internal static void Indexes(MigrationBuilder m, bool create, params (string Table, string[] Columns)[] indexes)
    {
        foreach (var (table, columns) in indexes)
        {
            var name = $"IX_{table}_{string.Join("_", columns)}";
            if (create) m.CreateIndex(name, table, columns);
            else m.DropIndex(name, table);
        }
    }
}
