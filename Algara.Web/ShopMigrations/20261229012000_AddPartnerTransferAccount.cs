using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Algara.Web.ShopMigrations;

public partial class AddPartnerTransferAccount : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>("TransferBank", "Partners", type: "nvarchar(120)", maxLength: 120, nullable: true);
        migrationBuilder.AddColumn<string>("TransferBic", "Partners", type: "nvarchar(11)", maxLength: 11, nullable: true);
        migrationBuilder.AddColumn<string>("TransferIban", "Partners", type: "nvarchar(34)", maxLength: 34, nullable: true);
        migrationBuilder.AddColumn<string>("TransferRecipient", "Partners", type: "nvarchar(160)", maxLength: 160, nullable: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn("TransferBank", "Partners");
        migrationBuilder.DropColumn("TransferBic", "Partners");
        migrationBuilder.DropColumn("TransferIban", "Partners");
        migrationBuilder.DropColumn("TransferRecipient", "Partners");
    }
}
