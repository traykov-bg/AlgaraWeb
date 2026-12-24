using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Algara.Web.ShopMigrations
{
    /// <inheritdoc />
    public partial class AddExternalSaleFiles : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ExternalSaleFiles",
                columns: table => new
                {
                    InvoiceN = table.Column<int>(type: "int", nullable: false),
                    DocumentN = table.Column<int>(type: "int", nullable: false),
                    FileName = table.Column<string>(type: "nvarchar(160)", maxLength: 160, nullable: false),
                    Contents = table.Column<byte[]>(type: "varbinary(max)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ExternalSaleFiles", x => x.InvoiceN);
                    table.CheckConstraint("CK_ExternalSaleFiles_Original", "DATALENGTH([Contents]) BETWEEN 1 AND 5242880 AND LEN(LTRIM([FileName])) > 0");
                    table.ForeignKey(
                        name: "FK_ExternalSaleFiles_InvoiceReceipts_InvoiceN_DocumentN",
                        columns: x => new { x.InvoiceN, x.DocumentN },
                        principalTable: "InvoiceReceipts",
                        principalColumns: new[] { "InvoiceN", "DocumentN" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ExternalSaleFiles_InvoiceN_DocumentN",
                table: "ExternalSaleFiles",
                columns: new[] { "InvoiceN", "DocumentN" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                EXEC(N'IF EXISTS (SELECT 1 FROM [ExternalSaleFiles] WITH (TABLOCKX, HOLDLOCK))
                       THROW 51051, N''Връщането ще изтрие оригиналите на външни фактури по разписка.'', 1;');
                """);

            migrationBuilder.DropTable(
                name: "ExternalSaleFiles");
        }
    }
}
