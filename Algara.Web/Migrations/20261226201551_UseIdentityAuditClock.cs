using Microsoft.EntityFrameworkCore.Migrations;
using static Algara.Web.Migrations.DatabaseAuditV1;

namespace Algara.Web.Migrations;

public partial class UseIdentityAuditClock : Migration
{
    private static readonly Stamp[] Fields =
    [
        new("AccessAuditEvents", "OccurredAt"),
        new("AccountEmailAuditEvents", "OccurredAt"),
        new("SmtpSettingsAuditEvents", "OccurredAt"),
        new("AccountEmailTokens"),
        new("EmailOutboxMessages"),
        new("UserSessions", Original: Source.Local),
        new("Users", Original: Source.Local),
        new("UsersAddresses", Original: Source.Address),
        new("UsersAddresses", "UpdatedAt", Source.Address, Nullable: true)
    ];

    private static void AuditIndexes(MigrationBuilder m, bool create) => Indexes(m, create,
        ("AccessAuditEvents", ["OccurredAtUtc"]),
        ("AccountEmailAuditEvents", ["PartnerN", "OccurredAtUtc"]),
        ("AccountEmailAuditEvents", ["UserN", "OccurredAtUtc"]),
        ("AccountEmailTokens", ["PartnerN", "CreatedAtUtc"]),
        ("AccountEmailTokens", ["UserN", "CreatedAtUtc"]),
        ("AccountEmailTokens", ["Email", "Purpose", "CreatedAtUtc"]),
        ("SmtpSettingsAuditEvents", ["OccurredAtUtc"]));

    private static void ConvertFields(MigrationBuilder m, bool upgrade)
    {
        AuditIndexes(m, false);
        foreach (var field in Fields)
        {
            if (upgrade) Upgrade(m, field);
            else Downgrade(m, field);
        }
        AuditIndexes(m, true);
    }

    protected override void Up(MigrationBuilder migrationBuilder) => ConvertFields(migrationBuilder, true);
    protected override void Down(MigrationBuilder migrationBuilder) => ConvertFields(migrationBuilder, false);
}
