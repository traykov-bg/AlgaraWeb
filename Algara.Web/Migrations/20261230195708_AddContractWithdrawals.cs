using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Algara.Web.Migrations
{
    /// <inheritdoc />
    public partial class AddContractWithdrawals : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ContractWithdrawals",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    SubmittedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    Name = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: false),
                    Contract = table.Column<string>(type: "nvarchar(160)", maxLength: 160, nullable: false),
                    Email = table.Column<string>(type: "nvarchar(160)", maxLength: 160, nullable: false),
                    Items = table.Column<string>(type: "nvarchar(400)", maxLength: 400, nullable: true),
                    English = table.Column<bool>(type: "bit", nullable: false),
                    ReceiptText = table.Column<string>(type: "nvarchar(3000)", maxLength: 3000, nullable: false),
                    EmailMessageId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ReviewedByUserN = table.Column<int>(type: "int", nullable: true),
                    ReviewedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ContractWithdrawals", x => x.Id);
                    table.CheckConstraint("CK_ContractWithdrawals_Review", "([ReviewedByUserN] IS NULL AND [ReviewedAtUtc] IS NULL) OR ([ReviewedByUserN] IS NOT NULL AND [ReviewedAtUtc] IS NOT NULL)");
                    table.ForeignKey(
                        name: "FK_ContractWithdrawals_EmailOutboxMessages_EmailMessageId",
                        column: x => x.EmailMessageId,
                        principalTable: "EmailOutboxMessages",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ContractWithdrawals_EmailMessageId",
                table: "ContractWithdrawals",
                column: "EmailMessageId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ContractWithdrawals_SubmittedAtUtc",
                table: "ContractWithdrawals",
                column: "SubmittedAtUtc");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                IF EXISTS (SELECT 1 FROM [ContractWithdrawals] WITH (TABLOCKX, HOLDLOCK))
                    THROW 51094, 'Cannot remove recorded contract withdrawals.', 1;
                """);

            migrationBuilder.DropTable(
                name: "ContractWithdrawals");
        }
    }
}
