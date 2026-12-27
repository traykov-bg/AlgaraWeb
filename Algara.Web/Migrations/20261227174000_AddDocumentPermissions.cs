using Algara.Identity.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Algara.Web.Migrations;

[DbContext(typeof(IdentityDbContext))]
[Migration("20261227174000_AddDocumentPermissions")]
public sealed class AddDocumentPermissions : Migration
{
    // Only extend the catalog. Existing roles keep their assigned grants.
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        INSERT INTO Permissions ([Key], Module, Name, AdminOnly) VALUES
        (N'Sales.View', N'Продажби и фактури', N'Преглед на продажбите', 0),
        (N'Sales.Print', N'Продажби и фактури', N'Печат и PDF на продажби', 0),
        (N'Sales.Handover', N'Продажби и фактури', N'Предаване и разписка', 0),
        (N'Sales.Issue', N'Продажби и фактури', N'Издаване на фактури и проформи', 0),
        (N'Sales.Correct', N'Продажби и фактури', N'Корекции и известия', 0),
        (N'Sales.Cancel', N'Продажби и фактури', N'Анулиране на документ', 0),
        (N'Sales.Report', N'Продажби и фактури', N'Приключване на месечен отчет', 0),
        (N'Warehouse.View', N'Склад', N'Наличности и движения', 0),
        (N'Warehouse.Transfer', N'Склад', N'Прехвърляне по текуща стойност', 0),
        (N'Warehouse.Inventory', N'Склад', N'Инвентаризация и брак', 0),
        (N'Warehouse.Production', N'Склад', N'Приемане от производство', 0),
        (N'Warehouse.Revalue', N'Склад', N'Промяна на трансферна цена', 0),
        (N'Prices.Purchase', N'Цени и себестойност', N'Покупни цени', 0),
        (N'Prices.Cost', N'Цени и себестойност', N'Складова себестойност', 0),
        (N'Suppliers.View', N'Доставчици', N'Преглед на доставки и количества', 0),
        (N'Suppliers.Receive', N'Доставчици', N'Въвеждане на доставка', 0),
        (N'Suppliers.Invoices', N'Доставчици', N'Входящи фактури и оригинали', 0),
        (N'Suppliers.Correct', N'Доставчици', N'Входящи известия и корекции', 0),
        (N'Suppliers.Return', N'Доставчици', N'Връщане на стока', 0),
        (N'Suppliers.Settle', N'Доставчици', N'Възстановяване и прихващане', 0);
        """);

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        DECLARE @keys TABLE ([Key] nvarchar(100) PRIMARY KEY);
        INSERT INTO @keys VALUES
        (N'Sales.View'), (N'Sales.Print'), (N'Sales.Handover'), (N'Sales.Issue'), (N'Sales.Correct'), (N'Sales.Cancel'), (N'Sales.Report'),
        (N'Warehouse.View'), (N'Warehouse.Transfer'), (N'Warehouse.Inventory'), (N'Warehouse.Production'), (N'Warehouse.Revalue'),
        (N'Prices.Purchase'), (N'Prices.Cost'),
        (N'Suppliers.View'), (N'Suppliers.Receive'), (N'Suppliers.Invoices'), (N'Suppliers.Correct'), (N'Suppliers.Return'), (N'Suppliers.Settle');
        IF EXISTS (SELECT 1 FROM RolePermissions WHERE PermissionKey IN (SELECT [Key] FROM @keys))
            THROW 51000, 'Cannot discard assigned document permissions.', 1;
        DELETE FROM Permissions WHERE [Key] IN (SELECT [Key] FROM @keys);
        """);
}
