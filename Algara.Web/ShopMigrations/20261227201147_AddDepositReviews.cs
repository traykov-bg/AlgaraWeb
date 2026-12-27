using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Algara.Web.ShopMigrations
{
    /// <inheritdoc />
    public partial class AddDepositReviews : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_SalesReportSources_Amounts",
                table: "SalesReportSources");

            migrationBuilder.DropCheckConstraint(
                name: "CK_SalesReportSources_Source",
                table: "SalesReportSources");

            migrationBuilder.CreateTable(
                name: "DepositReviews",
                columns: table => new
                {
                    N = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    CompanyN = table.Column<int>(type: "int", nullable: false),
                    OrderN = table.Column<int>(type: "int", nullable: false),
                    Period = table.Column<DateOnly>(type: "date", nullable: false),
                    SubmissionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ActorId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: false),
                    ActorName = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: false),
                    Created = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false, defaultValueSql: "SYSDATETIMEOFFSET()"),
                    Fingerprint = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    Reopened = table.Column<bool>(type: "bit", nullable: false),
                    Choices = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    Settlement = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    Note = table.Column<string>(type: "nvarchar(600)", maxLength: 600, nullable: true),
                    RefundDate = table.Column<DateOnly>(type: "date", nullable: true),
                    RefundAmount = table.Column<decimal>(type: "decimal(19,2)", precision: 19, scale: 2, nullable: false),
                    Snapshot = table.Column<string>(type: "nvarchar(max)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DepositReviews", x => x.N);
                    table.CheckConstraint("CK_DepositReviews_Decision", "([Reopened] = 1 AND [Choices] = '[]' AND [Note] IS NULL AND [Settlement] IS NULL AND [RefundAmount] = 0 AND [RefundDate] IS NULL) OR ([Reopened] = 0 AND [Choices] <> '[]' AND [Note] IS NOT NULL AND LEN([Note]) > 0 AND (([RefundAmount] = 0 AND [RefundDate] IS NULL AND [Settlement] IS NOT NULL) OR ([RefundAmount] > 0 AND [RefundDate] IS NOT NULL AND [RefundDate] BETWEEN [Period] AND EOMONTH([Period]))))");
                    table.CheckConstraint("CK_DepositReviews_Source", "DAY([Period]) = 1 AND LEN([Fingerprint]) = 64 AND ISJSON([Snapshot]) = 1 AND ISJSON([Choices]) = 1");
                    table.ForeignKey(
                        name: "FK_DepositReviews_Orders_OrderN",
                        column: x => x.OrderN,
                        principalTable: "Orders",
                        principalColumn: "N",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_DepositReviews_Partners_CompanyN",
                        column: x => x.CompanyN,
                        principalTable: "Partners",
                        principalColumn: "N",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.AddCheckConstraint(
                name: "CK_SalesReportSources_Amounts",
                table: "SalesReportSources",
                sql: "[NetAmount] + [VatAmount] = [TotalAmount] AND (([Kind] IN ('Sale','Deposit','RefundUndo') AND [TotalAmount] >= 0) OR ([Kind] IN ('PriorCorrection') AND [TotalAmount] = 0 AND [NetAmount] = 0) OR ([Kind] IN ('Credit','Deduction','Refund') AND [TotalAmount] <= 0))");

            migrationBuilder.AddCheckConstraint(
                name: "CK_SalesReportSources_Source",
                table: "SalesReportSources",
                sql: "([Kind] IN ('Sale','Credit') AND [DocumentN] IS NOT NULL AND [PaymentN] IS NULL) OR ([Kind] IN ('Deposit','Deduction','Refund','RefundUndo','PriorCorrection') AND [DocumentN] IS NULL AND [PaymentN] IS NOT NULL)");

            migrationBuilder.CreateIndex(
                name: "IX_DepositReviews_CompanyN_Period_OrderN_N",
                table: "DepositReviews",
                columns: new[] { "CompanyN", "Period", "OrderN", "N" });

            migrationBuilder.CreateIndex(
                name: "IX_DepositReviews_OrderN",
                table: "DepositReviews",
                column: "OrderN");

            migrationBuilder.CreateIndex(
                name: "IX_DepositReviews_SubmissionId",
                table: "DepositReviews",
                column: "SubmissionId",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                IF EXISTS (SELECT 1 FROM [DepositReviews]) OR
                   EXISTS (SELECT 1 FROM [SalesReportSources] WHERE [Kind] IN ('PriorCorrection', 'RefundUndo'))
                    THROW 51000, 'Deposit review history must be preserved.', 1;
                """);

            migrationBuilder.DropTable(
                name: "DepositReviews");

            migrationBuilder.DropCheckConstraint(
                name: "CK_SalesReportSources_Amounts",
                table: "SalesReportSources");

            migrationBuilder.DropCheckConstraint(
                name: "CK_SalesReportSources_Source",
                table: "SalesReportSources");

            migrationBuilder.AddCheckConstraint(
                name: "CK_SalesReportSources_Amounts",
                table: "SalesReportSources",
                sql: "[NetAmount] + [VatAmount] = [TotalAmount] AND (([Kind] IN ('Sale','Deposit') AND [TotalAmount] >= 0) OR ([Kind] IN ('Credit','Deduction','Refund') AND [TotalAmount] <= 0))");

            migrationBuilder.AddCheckConstraint(
                name: "CK_SalesReportSources_Source",
                table: "SalesReportSources",
                sql: "([Kind] IN ('Sale','Credit') AND [DocumentN] IS NOT NULL AND [PaymentN] IS NULL) OR ([Kind] IN ('Deposit','Deduction','Refund') AND [DocumentN] IS NULL AND [PaymentN] IS NOT NULL)");
        }
    }
}
