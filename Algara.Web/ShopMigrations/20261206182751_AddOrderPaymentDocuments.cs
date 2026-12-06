using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Algara.Web.ShopMigrations
{
    /// <inheritdoc />
    public partial class AddOrderPaymentDocuments : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "OrderPaymentDocuments",
                columns: table => new
                {
                    OrderPaymentN = table.Column<long>(type: "bigint", nullable: false),
                    FileName = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: false),
                    Contents = table.Column<byte[]>(type: "varbinary(max)", nullable: false),
                    UploadedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    UploadedById = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OrderPaymentDocuments", x => x.OrderPaymentN);
                    table.CheckConstraint("CK_OrderPaymentDocuments_Size", "DATALENGTH([Contents]) BETWEEN 1 AND 5242880");
                    table.ForeignKey(
                        name: "FK_OrderPaymentDocuments_OrderPayments_OrderPaymentN",
                        column: x => x.OrderPaymentN,
                        principalTable: "OrderPayments",
                        principalColumn: "N",
                        onDelete: ReferentialAction.Restrict);
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                IF EXISTS (SELECT 1 FROM [OrderPaymentDocuments])
                    THROW 51035, 'Cannot remove payment documents while stored documents exist.', 1;
                """);
            migrationBuilder.DropTable(
                name: "OrderPaymentDocuments");
        }
    }
}
