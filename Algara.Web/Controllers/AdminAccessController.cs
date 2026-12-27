using Algara.Identity.Authorization;
using Algara.Identity.Data;
using Algara.Web.Authorization;
using Algara.Web.ViewModels.Admin;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Algara.Web.Controllers;

[Authorize(Policy = RequirePermissionAttribute.StaffPolicy)]
[ResponseCache(Location = ResponseCacheLocation.None, NoStore = true)]
[Route("admin/access")]
public sealed class AdminAccessController(IdentityDbContext db, AccessManagementService management) : Controller
{
    [HttpGet("")]
    [RequirePermission(PermissionCatalog.Access.ManagePermissions)]
    public async Task<IActionResult> Index(string? roleName = null, bool preview = false)
    {
        if (roleName != null && !StaffRoles.IsStaff(roleName)) return NotFound();
        var vm = new AdminAccessFormViewModel
        {
            RoleName = roleName ?? string.Empty,
            ShowEditor = roleName != null,
            IsPreview = preview && roleName != null
        };
        await PopulateAsync(vm, loadSelection: true);
        if (roleName != null && !vm.AvailableRoles.Contains(roleName)) return NotFound();
        return View(vm);
    }

    [HttpGet("create")]
    [RequirePermission(PermissionCatalog.Access.ManagePermissions)]
    public async Task<IActionResult> Create()
    {
        var vm = new AdminAccessFormViewModel { IsCreating = true, ShowEditor = true };
        await PopulateAsync(vm);
        return View(nameof(Index), vm);
    }

    [HttpPost("create")]
    [ValidateAntiForgeryToken]
    [RequirePermission(PermissionCatalog.Access.ManagePermissions)]
    public async Task<IActionResult> Create(AdminRoleCreateForm form)
    {
        if (ModelState.IsValid)
        {
            var result = await management.CreateRoleAsync(User, form.NewRoleName!, form.PermissionKeys, HttpContext.RequestAborted);
            if (result.Succeeded)
            {
                var name = StaffRoles.DisplayName(StaffRoles.CustomName(form.NewRoleName!));
                TempData["Success"] = $"Ролята „{name}“ е създадена. Можете да я зададете от „Потребители“.";
                return RedirectToAction(nameof(Index));
            }
            ModelState.AddModelError(string.Empty, result.Error ?? "Ролята не е създадена.");
        }
        var vm = new AdminAccessFormViewModel
        {
            IsCreating = true, ShowEditor = true, NewRoleName = form.NewRoleName, PermissionKeys = form.PermissionKeys
        };
        await PopulateAsync(vm);
        return View(nameof(Index), vm);
    }

    [HttpPost("")]
    [ValidateAntiForgeryToken]
    [RequirePermission(PermissionCatalog.Access.ManagePermissions)]
    public async Task<IActionResult> Index(AdminAccessFormViewModel vm)
    {
        if (!StaffRoles.IsStaff(vm.RoleName) || vm.RoleName == StaffRoles.Admin) return BadRequest();
        if (vm.PermissionKeys.Count > PermissionCatalog.All.Count)
            ModelState.AddModelError(string.Empty, "Изпратеният списък с права е невалиден.");
        if (ModelState.IsValid)
        {
            var result = await management.SaveRolePermissionsAsync(User, vm.RoleName, vm.PermissionKeys,
                vm.ExpectedVersion, HttpContext.RequestAborted);
            if (result.Succeeded)
            {
                TempData["Success"] = result.Changed
                    ? $"Правата за „{StaffRoles.DisplayName(vm.RoleName)}“ са записани. Промените важат от следващата заявка на служителите."
                    : "Няма промени в правата.";
                return RedirectToAction(nameof(Index));
            }
            ModelState.AddModelError(string.Empty, result.Error ?? "Правата не са записани.");
        }
        vm.ShowEditor = true;
        await PopulateAsync(vm);
        if (!vm.AvailableRoles.Contains(vm.RoleName)) return NotFound();
        return View(vm);
    }

    [HttpGet("history")]
    [RequirePermission(PermissionCatalog.Access.ViewHistory)]
    public async Task<IActionResult> History(int page = 1)
    {
        page = Math.Clamp(page, 1, 100000);
        var events = await db.AccessAuditEvents.AsNoTracking().OrderByDescending(e => e.Id)
            .Skip((page - 1) * 50).Take(51).ToListAsync(HttpContext.RequestAborted);
        return View(new AdminAccessHistoryViewModel { Events = events.Take(50).ToList(), Page = page, HasNextPage = events.Count > 50 });
    }

    private async Task PopulateAsync(AdminAccessFormViewModel vm, bool loadSelection = false)
    {
        var ct = HttpContext.RequestAborted;
        var roles = await db.Roles.AsNoTracking().Select(r => new
        {
            r.N, r.Name, r.PermissionsVersion,
            Members = db.UserRoles.Count(m => m.RoleN == r.N),
            Grants = db.RolePermissions.Where(p => p.RoleN == r.N).Select(p => p.PermissionKey).ToList()
        }).ToListAsync(ct);

        if (!loadSelection)
        {
            // Redisplay only editable selections after rejecting an invalid submission.
            vm.PermissionKeys = PermissionCatalog.All
                .Where(p => p.CanBeGrantedTo(vm.RoleName) && vm.PermissionKeys.Contains(p.Key)).Select(p => p.Key).ToList();
        }

        foreach (var role in roles.Where(r => StaffRoles.IsStaff(r.Name))
                     .OrderBy(r => !StaffRoles.All.Contains(r.Name)).ThenBy(r => r.N))
        {
            var grants = PermissionCatalog.All.Where(p => role.Name == StaffRoles.Admin ||
                (p.CanBeGrantedTo(role.Name) && role.Grants.Contains(p.Key))).ToList();
            vm.AvailableRoles.Add(role.Name);
            vm.MemberCounts[role.Name] = role.Members;
            vm.GrantCounts[role.Name] = grants.Count;
            if (vm.ShowEditor && role.Name != vm.RoleName)
                vm.PreviewGrants[role.Name] = grants.Select(p => p.Key).ToArray();
            vm.VisibleModules[role.Name] = grants.Where(p => p.Key.EndsWith(".View", StringComparison.Ordinal)
                || p.Key is PermissionCatalog.Access.ViewHistory or PermissionCatalog.Settings.Manage)
                .Select(p => p.Module).Distinct().ToArray();
            if (loadSelection && role.Name == vm.RoleName)
            {
                vm.ExpectedVersion = role.PermissionsVersion;
                vm.PermissionKeys = grants.Select(p => p.Key).ToList();
            }
        }
    }
}
