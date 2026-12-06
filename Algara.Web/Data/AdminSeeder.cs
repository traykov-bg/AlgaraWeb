using Algara.Identity.Data;
using Algara.Identity.Models;
using Algara.Identity.Authorization;
using Microsoft.EntityFrameworkCore;

namespace Algara.Web.Data
{
    public static class AdminSeeder
    {
        public static async Task SeedAsync(IdentityDbContext identityDb, IUserService userService)
        {
            // 1. Роля "Admin"
            if (!identityDb.Roles.Any(r => r.Name == "Admin"))
            {
                identityDb.Roles.Add(new ApplicationRole
                {
                    Name        = "Admin",
                    Description = "Системен администратор"
                });
                await identityDb.SaveChangesAsync();
            }

            // 2. Роля "User" (задава се автоматично на всеки нов потребител)
            if (!identityDb.Roles.Any(r => r.Name == "User"))
            {
                identityDb.Roles.Add(new ApplicationRole
                {
                    Name        = "User",
                    Description = "Регистриран потребител"
                });
                await identityDb.SaveChangesAsync();
            }

            // 3. Default admin потребител (само за чисто нова среда)
            const string address = "admin@algara.bg";
            if (await identityDb.UserRoles.AnyAsync(r => r.Role.Name == StaffRoles.Admin && r.User.IsActive))
                return;

            await using (var transaction = await identityDb.Database.BeginTransactionAsync())
            {
                await identityDb.Database.ExecuteSqlRawAsync("""
                    DECLARE @result int;
                    EXEC @result = sys.sp_getapplock @Resource=N'Algara.AccessManagement', @LockMode='Exclusive', @LockOwner='Transaction', @LockTimeout=15000;
                    IF @result < 0 THROW 51004, 'Access management is busy.', 1;
                    """);

                if (await identityDb.UserRoles.AnyAsync(r => r.Role.Name == StaffRoles.Admin && r.User.IsActive) ||
                    await AccountEmailAvailability.IsReservedAsync(identityDb, address, DateTime.UtcNow) ||
                    !await userService.RegisterUserAsync(address, address, "Admin@algara1"))
                    return;

                await transaction.CommitAsync();
            }

            await new AccessManagementService(identityDb).BootstrapAdminAsync(address);
        }
    }
}
