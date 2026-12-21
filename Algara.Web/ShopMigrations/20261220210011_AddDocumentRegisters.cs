using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace Algara.Web.ShopMigrations
{
    /// <inheritdoc />
    public partial class AddDocumentRegisters : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "DocumentTypes",
                columns: table => new
                {
                    N = table.Column<int>(type: "int", nullable: false),
                    Name = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    Direction = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DocumentTypes", x => x.N);
                    table.CheckConstraint("CK_DocumentTypes_Direction", "[Direction] IN (1, 2)");
                });

            migrationBuilder.CreateTable(
                name: "InvoiceNumbers",
                columns: table => new
                {
                    CompanyN = table.Column<int>(type: "int", nullable: false),
                    N = table.Column<int>(type: "int", nullable: false),
                    LastNumber = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_InvoiceNumbers", x => new { x.CompanyN, x.N });
                    table.CheckConstraint("CK_InvoiceNumbers_Values", "[N] > 0 AND [LastNumber] >= 0 AND ([N] <> 1 OR [LastNumber] <= 9999999999)");
                    table.ForeignKey(
                        name: "FK_InvoiceNumbers_Partners_CompanyN",
                        column: x => x.CompanyN,
                        principalTable: "Partners",
                        principalColumn: "N",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "InvoiceTypes",
                columns: table => new
                {
                    N = table.Column<int>(type: "int", nullable: false),
                    Name = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    Direction = table.Column<int>(type: "int", nullable: false),
                    InvoiceNumberN = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_InvoiceTypes", x => x.N);
                    table.CheckConstraint("CK_InvoiceTypes_Direction", "[Direction] IN (1, 2)");
                    table.CheckConstraint("CK_InvoiceTypes_Series", "[InvoiceNumberN] > 0");
                });

            migrationBuilder.CreateTable(
                name: "OwnCompanyRegisters",
                columns: table => new
                {
                    N = table.Column<int>(type: "int", nullable: false),
                    CompanyN = table.Column<int>(type: "int", nullable: true),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OwnCompanyRegisters", x => x.N);
                    table.CheckConstraint("CK_OwnCompanyRegisters_Singleton", "[N] = 1");
                    table.ForeignKey(
                        name: "FK_OwnCompanyRegisters_Partners_CompanyN",
                        column: x => x.CompanyN,
                        principalTable: "Partners",
                        principalColumn: "N",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "Stores",
                columns: table => new
                {
                    N = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Stores", x => x.N);
                    table.ForeignKey(
                        name: "FK_Stores_Partners_N",
                        column: x => x.N,
                        principalTable: "Partners",
                        principalColumn: "N",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "DocumentNumbers",
                columns: table => new
                {
                    StoreN = table.Column<int>(type: "int", nullable: false),
                    InNumber = table.Column<long>(type: "bigint", nullable: false),
                    OutNumber = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DocumentNumbers", x => x.StoreN);
                    table.CheckConstraint("CK_DocumentNumbers_Values", "[InNumber] >= 0 AND [OutNumber] >= 0");
                    table.ForeignKey(
                        name: "FK_DocumentNumbers_Stores_StoreN",
                        column: x => x.StoreN,
                        principalTable: "Stores",
                        principalColumn: "N",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.InsertData(
                table: "DocumentTypes",
                columns: new[] { "N", "Direction", "Name" },
                values: new object[,]
                {
                    { 1, 2, "Стокова разписка" },
                    { 2, 2, "Кредитна разписка" },
                    { 3, 1, "Доставка" },
                    { 4, 2, "Връщане към доставчик" },
                    { 5, 2, "Прехвърляне от склад" },
                    { 6, 1, "Прехвърляне в склад" },
                    { 7, 1, "Вход от производство" },
                    { 8, 2, "Брак" },
                    { 9, 1, "Инвентаризация – излишък" },
                    { 10, 2, "Инвентаризация – липса" },
                    { 11, 1, "Начални наличности" }
                });

            migrationBuilder.InsertData(
                table: "InvoiceTypes",
                columns: new[] { "N", "Direction", "InvoiceNumberN", "Name" },
                values: new object[,]
                {
                    { 1, 2, 1, "Фактура" },
                    { 2, 2, 1, "Кредитно известие" },
                    { 3, 2, 1, "Дебитно известие" },
                    { 4, 2, 1, "Авансова фактура" },
                    { 5, 2, 2, "Проформа фактура" },
                    { 6, 2, 3, "Отчет за продажбите" },
                    { 7, 1, 4, "Входяща фактура" },
                    { 8, 1, 4, "Входящо кредитно известие" },
                    { 9, 1, 4, "Входящо дебитно известие" }
                });

            migrationBuilder.InsertData(
                table: "OwnCompanyRegisters",
                columns: new[] { "N", "CompanyN" },
                values: new object[] { 1, null });

            migrationBuilder.CreateIndex(
                name: "IX_OwnCompanyRegisters_CompanyN",
                table: "OwnCompanyRegisters",
                column: "CompanyN");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                IF EXISTS (SELECT 1 FROM [OwnCompanyRegisters] WHERE [CompanyN] IS NOT NULL)
                    OR EXISTS (SELECT 1 FROM [Stores]) OR EXISTS (SELECT 1 FROM [InvoiceNumbers])
                    THROW 51040, N'Има настроена фирма, складове или номерация. Връщането ще загуби данни.', 1;
                """);

            migrationBuilder.DropTable(
                name: "DocumentNumbers");

            migrationBuilder.DropTable(
                name: "DocumentTypes");

            migrationBuilder.DropTable(
                name: "InvoiceNumbers");

            migrationBuilder.DropTable(
                name: "InvoiceTypes");

            migrationBuilder.DropTable(
                name: "OwnCompanyRegisters");

            migrationBuilder.DropTable(
                name: "Stores");
        }
    }
}
