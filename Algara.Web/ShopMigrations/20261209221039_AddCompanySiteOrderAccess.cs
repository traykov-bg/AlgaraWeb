using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Algara.Web.ShopMigrations
{
    /// <inheritdoc />
    public partial class AddCompanySiteOrderAccess : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // The old null rows represent unlinked accounts. Their dossier history is stored separately.
            migrationBuilder.Sql("DELETE FROM [PartnerAccountLinks] WHERE [PartnerN] IS NULL;");

            migrationBuilder.DropForeignKey(
                name: "FK_PartnerAccountLinks_Partners_PartnerN",
                table: "PartnerAccountLinks");

            migrationBuilder.DropIndex(
                name: "IX_PartnerAccountLinks_PartnerN",
                table: "PartnerAccountLinks");

            migrationBuilder.DropPrimaryKey(
                name: "PK_PartnerAccountLinks",
                table: "PartnerAccountLinks");

            migrationBuilder.AlterColumn<int>(
                name: "PartnerN",
                table: "PartnerAccountLinks",
                type: "int",
                nullable: false,
                oldClrType: typeof(int),
                oldType: "int",
                oldNullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "CanManageSiteOrderAccess",
                table: "PartnerAccountLinks",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "CanViewSiteOrders",
                table: "PartnerAccountLinks",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "IsActive",
                table: "PartnerAccountLinks",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.Sql("EXEC(N'UPDATE [PartnerAccountLinks] SET [IsActive] = 1;');");

            migrationBuilder.AddPrimaryKey(
                name: "PK_PartnerAccountLinks",
                table: "PartnerAccountLinks",
                columns: new[] { "UserN", "PartnerN" });

            migrationBuilder.CreateIndex(
                name: "IX_PartnerAccountLinks_PartnerN",
                table: "PartnerAccountLinks",
                column: "PartnerN");

            migrationBuilder.AddForeignKey(
                name: "FK_PartnerAccountLinks_Partners_PartnerN",
                table: "PartnerAccountLinks",
                column: "PartnerN",
                principalTable: "Partners",
                principalColumn: "N",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddCheckConstraint(
                name: "CK_PartnerAccountLinks_RevokedAccess",
                table: "PartnerAccountLinks",
                sql: "[IsActive] = 1 OR ([CanViewSiteOrders] = 0 AND [CanManageSiteOrderAccess] = 0)");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
            => migrationBuilder.Sql("THROW 51004, 'Restore a pre-migration backup to downgrade membership and visibility data.', 1;");
    }
}
