using Microsoft.AspNetCore.Authorization;

namespace Algara.Web.Authorization;

/// <summary>Every named permission is required; the role-to-permission assignments live in the database.</summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = true, Inherited = true)]
public class RequirePermissionAttribute : AuthorizeAttribute
{
    public const string Prefix = "Permission:";
    public const string StaffPolicy = "Staff";

    public string[] Permissions { get; }
    public RequirePermissionAttribute(params string[] permissions)
    {
        Permissions = permissions;
        Policy = Prefix + string.Join(',', permissions);
    }
}

/// <summary>For entry points shared by several modules. Each operation still checks its own permission.</summary>
public sealed class RequireAnyPermissionAttribute : RequirePermissionAttribute
{
    public const string AnyPrefix = "AnyPermission:";

    public RequireAnyPermissionAttribute(params string[] permissions) : base(permissions)
    {
        Policy = AnyPrefix + string.Join(',', permissions);
    }
}
