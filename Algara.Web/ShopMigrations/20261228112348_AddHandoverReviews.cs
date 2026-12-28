using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Algara.Web.ShopMigrations
{
    /// <inheritdoc />
    public partial class AddHandoverReviews : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "HandoverReviews",
                columns: table => new
                {
                    N = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    CompanyN = table.Column<int>(type: "int", nullable: false),
                    OrderN = table.Column<int>(type: "int", nullable: false),
                    Action = table.Column<string>(type: "nvarchar(6)", maxLength: 6, nullable: false),
                    Reason = table.Column<string>(type: "nvarchar(400)", maxLength: 400, nullable: false),
                    SubmissionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ActorId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: false),
                    ActorName = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: false),
                    Created = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false, defaultValueSql: "SYSDATETIMEOFFSET()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_HandoverReviews", x => x.N);
                    table.CheckConstraint("CK_HandoverReviews_Action", "[Action] COLLATE Latin1_General_100_BIN2 IN (N'Defer', N'Leave', N'Reopen') AND DATALENGTH([Action]) = 2 * LEN([Action])");
                    table.CheckConstraint("CK_HandoverReviews_Reason", "LEN(TRIM(NCHAR(9) + NCHAR(10) + NCHAR(13) + NCHAR(32) + NCHAR(160) FROM [Reason])) > 0");
                    table.ForeignKey(
                        name: "FK_HandoverReviews_Orders_OrderN",
                        column: x => x.OrderN,
                        principalTable: "Orders",
                        principalColumn: "N",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_HandoverReviews_Partners_CompanyN",
                        column: x => x.CompanyN,
                        principalTable: "Partners",
                        principalColumn: "N",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_HandoverReviews_CompanyN_OrderN_N",
                table: "HandoverReviews",
                columns: new[] { "CompanyN", "OrderN", "N" },
                descending: new[] { false, false, true });

            migrationBuilder.CreateIndex(
                name: "IX_HandoverReviews_OrderN",
                table: "HandoverReviews",
                column: "OrderN");

            migrationBuilder.CreateIndex(
                name: "IX_HandoverReviews_SubmissionId",
                table: "HandoverReviews",
                column: "SubmissionId",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                IF EXISTS (SELECT 1 FROM [HandoverReviews])
                    THROW 51079, N'Има записани прегледи на предадени поръчки. Връщането ще изтрие историята им.', 1;
                """);

            migrationBuilder.DropTable(
                name: "HandoverReviews");
        }
    }
}
