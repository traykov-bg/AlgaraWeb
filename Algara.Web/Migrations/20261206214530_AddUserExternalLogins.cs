using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Algara.Web.Migrations
{
    /// <inheritdoc />
    public partial class AddUserExternalLogins : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ExternalLoginGrants",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ExpiresAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ExternalLoginGrants", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "UserExternalLogins",
                columns: table => new
                {
                    Provider = table.Column<string>(type: "varchar(16)", unicode: false, maxLength: 16, nullable: false, collation: "Latin1_General_100_BIN2"),
                    Subject = table.Column<string>(type: "nvarchar(255)", maxLength: 255, nullable: false, collation: "Latin1_General_100_BIN2"),
                    UserN = table.Column<int>(type: "int", nullable: false),
                    LinkedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_UserExternalLogins", x => new { x.Provider, x.Subject });
                    table.CheckConstraint("CK_UserExternalLogins_Provider", "[Provider] IN ('google', 'facebook', 'apple') AND DATALENGTH([Provider]) = LEN([Provider])");
                    table.CheckConstraint("CK_UserExternalLogins_Subject", "DATALENGTH([Subject]) > 0 AND DATALENGTH([Subject]) = DATALENGTH(LTRIM(RTRIM([Subject])))");
                    table.ForeignKey(
                        name: "FK_UserExternalLogins_Users_UserN",
                        column: x => x.UserN,
                        principalTable: "Users",
                        principalColumn: "N",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ExternalLoginGrants_ExpiresAtUtc",
                table: "ExternalLoginGrants",
                column: "ExpiresAtUtc");

            migrationBuilder.CreateIndex(
                name: "IX_UserExternalLogins_UserN_Provider",
                table: "UserExternalLogins",
                columns: new[] { "UserN", "Provider" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                IF EXISTS (SELECT 1 FROM [UserExternalLogins])
                    THROW 51000, 'Existing external sign-ins prevent removal of UserExternalLogins.', 1;
                """);

            migrationBuilder.DropTable(
                name: "ExternalLoginGrants");

            migrationBuilder.DropTable(
                name: "UserExternalLogins");
        }
    }
}
