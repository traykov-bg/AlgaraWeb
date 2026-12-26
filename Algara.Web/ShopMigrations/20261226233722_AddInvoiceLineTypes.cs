using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace Algara.Web.ShopMigrations
{
    /// <inheritdoc />
    public partial class AddInvoiceLineTypes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "InvoiceLineTypes",
                columns: table => new
                {
                    N = table.Column<int>(type: "int", nullable: false),
                    Name = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_InvoiceLineTypes", x => x.N);
                    table.CheckConstraint("CK_InvoiceLineTypes_Name", "LEN(LTRIM([Name])) > 0");
                });

            migrationBuilder.InsertData(
                table: "InvoiceLineTypes",
                columns: new[] { "N", "Name" },
                values: new object[,]
                {
                    { 1, "Стока или услуга по фактура или проформа" },
                    { 2, "Аванс" },
                    { 3, "Приспадане на аванс" },
                    { 4, "Кредитно известие" },
                    { 5, "Увеличение на цена по дебитно известие" },
                    { 6, "Допълнителна услуга по дебитно известие" }
                });

            migrationBuilder.CreateIndex(
                name: "IX_InvoiceItems_LineType",
                table: "InvoiceItems",
                column: "LineType");

            migrationBuilder.AddForeignKey(
                name: "FK_InvoiceItems_InvoiceLineTypes_LineType",
                table: "InvoiceItems",
                column: "LineType",
                principalTable: "InvoiceLineTypes",
                principalColumn: "N",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_InvoiceItems_InvoiceLineTypes_LineType",
                table: "InvoiceItems");

            migrationBuilder.DropTable(
                name: "InvoiceLineTypes");

            migrationBuilder.DropIndex(
                name: "IX_InvoiceItems_LineType",
                table: "InvoiceItems");
        }
    }
}
