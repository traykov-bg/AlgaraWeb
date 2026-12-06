using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Algara.Web.Migrations
{
    /// <inheritdoc />
    public partial class AddAccountEmailChange : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_AccountEmailTokens_Purpose",
                table: "AccountEmailTokens");

            migrationBuilder.DropCheckConstraint(
                name: "CK_AccountEmailTokens_Target",
                table: "AccountEmailTokens");

            migrationBuilder.AddColumn<string>(
                name: "ExpectedEmail",
                table: "AccountEmailTokens",
                type: "nvarchar(256)",
                maxLength: 256,
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "CK_AccountEmailTokens_Purpose",
                table: "AccountEmailTokens",
                sql: "[Purpose] IN (1,2,3,4,5)");

            // Compile the check after the new column exists, including in idempotent scripts.
            migrationBuilder.Sql("""
                EXEC(N'ALTER TABLE [AccountEmailTokens] ADD CONSTRAINT [CK_AccountEmailTokens_Target] CHECK (
                    ([Purpose] IN (1,2) AND [ExpectedEmail] IS NULL AND [UserN] IS NOT NULL AND [PartnerN] IS NULL AND [ExpectedSecurityStamp] IS NOT NULL) OR
                    ([Purpose]=3 AND [ExpectedEmail] IS NULL AND [PartnerN] IS NOT NULL AND [PartnerN]>0 AND [CreatedById] IS NOT NULL AND [PartnerVersion] IS NOT NULL AND DATALENGTH([PartnerVersion])=8) OR
                    ([Purpose] IN (4,5) AND [ExpectedEmail] IS NOT NULL AND [ExpectedEmail]<>[Email] AND [UserN] IS NOT NULL AND [PartnerN] IS NULL AND
                        (([Purpose]=4 AND [ExpectedSecurityStamp] IS NOT NULL) OR ([Purpose]=5 AND [ExpectedSecurityStamp] IS NULL)))
                )');
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                IF EXISTS (SELECT 1 FROM [AccountEmailTokens] WHERE [Purpose] IN (4,5))
                    THROW 51000, 'Cannot remove email change or recovery history.', 1;
                """);

            migrationBuilder.DropCheckConstraint(
                name: "CK_AccountEmailTokens_Purpose",
                table: "AccountEmailTokens");

            migrationBuilder.DropCheckConstraint(
                name: "CK_AccountEmailTokens_Target",
                table: "AccountEmailTokens");

            migrationBuilder.DropColumn(
                name: "ExpectedEmail",
                table: "AccountEmailTokens");

            migrationBuilder.AddCheckConstraint(
                name: "CK_AccountEmailTokens_Purpose",
                table: "AccountEmailTokens",
                sql: "[Purpose] IN (1,2,3)");

            migrationBuilder.AddCheckConstraint(
                name: "CK_AccountEmailTokens_Target",
                table: "AccountEmailTokens",
                sql: "([Purpose] IN (1,2) AND [UserN] IS NOT NULL AND [PartnerN] IS NULL AND [ExpectedSecurityStamp] IS NOT NULL) OR ([Purpose]=3 AND [PartnerN] IS NOT NULL AND [PartnerN]>0 AND [CreatedById] IS NOT NULL AND [PartnerVersion] IS NOT NULL AND DATALENGTH([PartnerVersion])=8)");
        }
    }
}
