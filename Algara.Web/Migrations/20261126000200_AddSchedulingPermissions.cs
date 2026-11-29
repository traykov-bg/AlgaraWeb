using Algara.Identity.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Algara.Web.Migrations;

[DbContext(typeof(IdentityDbContext))]
[Migration("20261126000200_AddSchedulingPermissions")]
public sealed class AddSchedulingPermissions : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        INSERT INTO Permissions ([Key], Module, Name, AdminOnly) VALUES
        (N'Scheduling.View', N'График', N'Преглед на посещения и екипи', 0),
        (N'Scheduling.Manage', N'График', N'Организиране на графика и екипите', 0),
        (N'Scheduling.Override', N'График', N'Разрешаване на застъпващи се посещения', 0);
        """);

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        IF EXISTS (SELECT 1 FROM RolePermissions WHERE PermissionKey IN (N'Scheduling.View',N'Scheduling.Manage',N'Scheduling.Override'))
            THROW 51000, 'Cannot discard configured scheduling grants.', 1;
        DELETE FROM Permissions WHERE [Key] IN (N'Scheduling.View',N'Scheduling.Manage',N'Scheduling.Override');
        """);
}
