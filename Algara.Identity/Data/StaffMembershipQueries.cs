using Algara.Identity.Authorization;

namespace Algara.Identity.Data;

public static class StaffMembershipQueries
{
    // Exclude the whole reserved namespace from customer-only flows. Granting access
    // additionally requires the exact canonical role name in StaffAccessService.
    public static IQueryable<UserRole> StaffMemberships(this IdentityDbContext db)
    {
        var builtIns = StaffRoles.All.ToArray();
        return db.UserRoles.Where(m => builtIns.Contains(m.Role.Name) || m.Role.Name.StartsWith(StaffRoles.CustomPrefix));
    }
}
