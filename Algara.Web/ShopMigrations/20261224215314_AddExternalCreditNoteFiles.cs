using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Algara.Web.ShopMigrations
{
    /// <inheritdoc />
    public partial class AddExternalCreditNoteFiles : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ExternalCreditNoteFiles",
                columns: table => new
                {
                    InvoiceN = table.Column<int>(type: "int", nullable: false),
                    FileName = table.Column<string>(type: "nvarchar(160)", maxLength: 160, nullable: false),
                    Contents = table.Column<byte[]>(type: "varbinary(max)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ExternalCreditNoteFiles", x => x.InvoiceN);
                    table.CheckConstraint("CK_ExternalCreditNoteFiles_Original", "DATALENGTH([Contents]) BETWEEN 1 AND 5242880 AND LEN(LTRIM([FileName])) > 0");
                    table.ForeignKey(
                        name: "FK_ExternalCreditNoteFiles_InvoiceCreditNotes_InvoiceN",
                        column: x => x.InvoiceN,
                        principalTable: "InvoiceCreditNotes",
                        principalColumn: "InvoiceN",
                        onDelete: ReferentialAction.Restrict);
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                EXEC(N'IF EXISTS (SELECT 1 FROM [ExternalCreditNoteFiles] WITH (TABLOCKX, HOLDLOCK))
                       THROW 51052, N''Връщането ще изтрие оригиналите на външни кредитни известия.'', 1;');
                """);

            migrationBuilder.DropTable(
                name: "ExternalCreditNoteFiles");
        }
    }
}
