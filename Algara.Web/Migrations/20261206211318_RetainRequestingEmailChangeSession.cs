using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Algara.Web.Migrations
{
    /// <inheritdoc />
    public partial class RetainRequestingEmailChangeSession : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "RequestSessionId",
                table: "AccountEmailTokens",
                type: "nvarchar(128)",
                maxLength: 128,
                nullable: true);

            // Compile the check after the new column exists, including in idempotent scripts.
            migrationBuilder.Sql("""
                EXEC(N'ALTER TABLE [AccountEmailTokens] ADD CONSTRAINT [CK_AccountEmailTokens_RequestSession]
                    CHECK ([RequestSessionId] IS NULL OR ([Purpose]=4 AND LEN([RequestSessionId])>0))');
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_AccountEmailTokens_RequestSession",
                table: "AccountEmailTokens");

            migrationBuilder.DropColumn(
                name: "RequestSessionId",
                table: "AccountEmailTokens");
        }
    }
}
