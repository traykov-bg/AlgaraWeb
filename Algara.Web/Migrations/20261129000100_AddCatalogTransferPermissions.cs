using Algara.Identity.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Algara.Web.Migrations;

[DbContext(typeof(IdentityDbContext))]
[Migration("20261129000100_AddCatalogTransferPermissions")]
public sealed class AddCatalogTransferPermissions : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        INSERT INTO Permissions ([Key], Module, Name, AdminOnly) VALUES
        (N'Products.Export', N'Продукти', N'Експорт на каталог', 0),
        (N'Products.Import', N'Продукти', N'Импорт на каталог и наличности', 0);
        """);

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        IF EXISTS (SELECT 1 FROM RolePermissions WHERE PermissionKey IN (N'Products.Export',N'Products.Import'))
            THROW 51000, 'Cannot discard configured catalog transfer grants.', 1;
        DELETE FROM Permissions WHERE [Key] IN (N'Products.Export',N'Products.Import');
        """);
}
