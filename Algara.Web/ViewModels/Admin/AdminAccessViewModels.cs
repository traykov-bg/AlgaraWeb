using Algara.Identity.Authorization;
using Algara.Identity.Data;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using System.ComponentModel.DataAnnotations;

namespace Algara.Web.ViewModels.Admin;

public sealed class AdminAccessFormViewModel
{
    [Required, StringLength(100)]
    public string RoleName { get; set; } = string.Empty;
    [BindRequired, Range(0, long.MaxValue)]
    public long ExpectedVersion { get; set; }
    public List<string> PermissionKeys { get; set; } = [];
    [BindNever] public bool ShowEditor { get; set; }
    [BindNever] public bool IsCreating { get; init; }
    [BindNever] public bool IsPreview { get; init; }
    [BindNever] public string? NewRoleName { get; init; }
    [BindNever] public List<string> AvailableRoles { get; } = [];
    [BindNever] public Dictionary<string, int> MemberCounts { get; } = [];
    [BindNever] public Dictionary<string, string[]> PreviewGrants { get; } = [];
    [BindNever] public Dictionary<string, int> GrantCounts { get; } = [];
    [BindNever] public Dictionary<string, string[]> VisibleModules { get; } = [];
    public IReadOnlyList<PermissionDefinition> Definitions => PermissionCatalog.All;
    public bool IsReadOnly => IsPreview || RoleName == StaffRoles.Admin;

    public static string RoleLabel(string name) => StaffRoles.DisplayName(name);
}

public sealed class AdminRoleCreateForm
{
    [Required(ErrorMessage = "Въведете име за новата роля.")]
    [StringLength(StaffRoles.MaxCustomNameLength, ErrorMessage = "Името на ролята може да съдържа до {1} знака.")]
    public string? NewRoleName { get; set; }
    public List<string> PermissionKeys { get; set; } = [];
}

public sealed class AdminAccessHistoryViewModel
{
    public List<AccessAuditEvent> Events { get; set; } = [];
    public int Page { get; set; } = 1;
    public bool HasNextPage { get; set; }
}
