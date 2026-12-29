using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Algara.Web.ShopMigrations
{
    /// <inheritdoc />
    public partial class AddOrderAutomation : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "OrderAutomationSettings",
                columns: table => new
                {
                    N = table.Column<int>(type: "int", nullable: false),
                    AutoCancel = table.Column<bool>(type: "bit", nullable: false),
                    ExpiryDays = table.Column<int>(type: "int", nullable: false),
                    ReminderHours = table.Column<int>(type: "int", nullable: false),
                    AutoConfirm = table.Column<bool>(type: "bit", nullable: false),
                    NotifyOverdue = table.Column<bool>(type: "bit", nullable: false),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OrderAutomationSettings", x => x.N);
                    table.CheckConstraint("CK_OrderAutomationSettings_Limits", "[N] = 1 AND [ExpiryDays] BETWEEN 1 AND 365 AND [ReminderHours] >= 0 AND [ReminderHours] < 24 * [ExpiryDays]");
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                IF EXISTS (SELECT 1 FROM [OrderAutomationSettings])
                    THROW 51089, 'Saved order automation settings would be lost on downgrade.', 1;
                """);
            migrationBuilder.DropTable(
                name: "OrderAutomationSettings");
        }
    }
}
