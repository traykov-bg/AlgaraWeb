using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Algara.Data.Data;

public partial class ShopDbContext
{
    // Serializes product code, category and promotion checks with the corresponding writes.
    // A caller already inside a transaction owns that transaction and receives no separate lease.
    public virtual async Task<IDbContextTransaction?> BeginCatalogWriteAsync(CancellationToken cancellationToken = default)
    {
        if (!Database.IsSqlServer()) return null;
        var transaction = Database.CurrentTransaction == null
            ? await Database.BeginTransactionAsync(cancellationToken) : null;
        try
        {
            await Database.ExecuteSqlRawAsync("""
                DECLARE @result int;
                EXEC @result = sys.sp_getapplock @Resource=N'Algara:ProductCodes',
                    @LockMode='Exclusive', @LockOwner='Transaction', @LockTimeout=15000;
                IF @result < 0 THROW 51001, 'Could not acquire catalog lock.', 1;
                """, cancellationToken);
            return transaction;
        }
        catch
        {
            if (transaction != null) await transaction.DisposeAsync();
            throw;
        }
    }
}
