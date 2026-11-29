using Algara.Identity.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Algara.Web.Migrations;

[DbContext(typeof(IdentityDbContext))]
[Migration("20261126000100_AddOrderEditPermission")]
public sealed class AddOrderEditPermission : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("INSERT INTO Permissions ([Key], Module, Name, AdminOnly) VALUES (N'Orders.Edit', N'Поръчки', N'Редакция преди изпращане', 0);");
    protected override void Down(MigrationBuilder migrationBuilder) => throw new NotSupportedException("Cannot discard configured order-editing grants.");
}
