using Algara.Data.Data;
using Microsoft.EntityFrameworkCore;

namespace Algara.Web.Services.Scheduling;

internal static class ScheduleWriteLock
{
    internal static Task AcquireAsync(ShopDbContext db, CancellationToken ct) =>
        db.Database.ExecuteSqlRawAsync("""
            DECLARE @r int;
            EXEC @r=sys.sp_getapplock @Resource=N'Algara.AccessManagement', @LockMode='Exclusive', @LockOwner='Transaction', @LockTimeout=15000;
            IF @r<0 THROW 51004, 'Access management busy.', 1;
            EXEC @r=sys.sp_getapplock @Resource=N'Algara.Scheduling', @LockMode='Exclusive', @LockOwner='Transaction', @LockTimeout=15000;
            IF @r<0 THROW 51004, 'Schedule busy.', 1;
            """, ct);
}
