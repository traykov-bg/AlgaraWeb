using Algara.Data.Data;
using Algara.Identity.Authorization;
using Algara.Web.Authorization;
using Algara.Web.Localization;
using Algara.Web.Services.Scheduling;
using Algara.Web.ViewModels.Admin;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;

namespace Algara.Web.Controllers;

[Authorize(Policy = "Staff")]
[ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
[Route("admin/schedule/teams")]
[RequirePermission(PermissionCatalog.Scheduling.View)]
public sealed class AdminScheduleTeamsController(ShopDbContext db, ScheduleRosterService service,
    IStringLocalizer<ScheduleRosterResources> text) : Controller
{
    [HttpGet("")]
    public async Task<IActionResult> Index(CancellationToken ct)
    {
        var teams = await db.ScheduleTeams.AsNoTracking().OrderByDescending(t => t.IsActive).ThenBy(t => t.Name)
            .Select(t => new ScheduleRosterTeam(t.N, t.Name, t.IsActive, t.Members.OrderBy(m => m.Person.Name)
                .Select(m => new ScheduleRosterPerson(m.PersonN, m.Person.Name, m.Person.IsActive)).ToList())).ToListAsync(ct);
        var people = await db.SchedulePeople.AsNoTracking().OrderByDescending(p => p.IsActive).ThenBy(p => p.Name)
            .Select(p => new ScheduleRosterPerson(p.N, p.Name, p.IsActive)).ToListAsync(ct);
        return View(new ScheduleRosterIndex(teams, people));
    }

    [HttpGet("new", Name = "ScheduleTeamNew")]
    [HttpGet("{n:int:min(1)}/edit", Name = "ScheduleTeamEdit")]
    [RequirePermission(PermissionCatalog.Scheduling.Manage)]
    public async Task<IActionResult> Team([FromRoute] int? n, CancellationToken ct)
    {
        var form = new ScheduleRosterForm();
        if (n.HasValue)
        {
            var team = await db.ScheduleTeams.AsNoTracking().Include(t => t.Members).SingleOrDefaultAsync(t => t.N == n, ct);
            if (team == null) return NotFound();
            form.Name = team.Name;
            form.IsActive = team.IsActive;
            form.Version = Convert.ToBase64String(team.RowVersion);
            form.MemberNs = team.Members.Select(m => m.PersonN).ToList();
        }
        return await EditorAsync(form, true, ct);
    }

    [HttpGet("people/new", Name = "SchedulePersonNew")]
    [HttpGet("people/{n:int:min(1)}/edit", Name = "SchedulePersonEdit")]
    [RequirePermission(PermissionCatalog.Scheduling.Manage)]
    public async Task<IActionResult> Person([FromRoute] int? n, CancellationToken ct)
    {
        var form = new ScheduleRosterForm();
        if (n.HasValue)
        {
            var person = await db.SchedulePeople.AsNoTracking().SingleOrDefaultAsync(p => p.N == n, ct);
            if (person == null) return NotFound();
            form.Name = person.Name;
            form.IsActive = person.IsActive;
            form.Version = Convert.ToBase64String(person.RowVersion);
        }
        return await EditorAsync(form, false, ct);
    }

    [HttpPost("new"), HttpPost("{n:int:min(1)}/edit"), ValidateAntiForgeryToken]
    [RequirePermission(PermissionCatalog.Scheduling.Manage)]
    public Task<IActionResult> SaveTeam([FromRoute] int? n, ScheduleRosterForm form, CancellationToken ct) =>
        SaveAsync(n, true, form, ct);

    [HttpPost("people/new"), HttpPost("people/{n:int:min(1)}/edit"), ValidateAntiForgeryToken]
    [RequirePermission(PermissionCatalog.Scheduling.Manage)]
    public Task<IActionResult> SavePerson([FromRoute] int? n, ScheduleRosterForm form, CancellationToken ct) =>
        SaveAsync(n, false, form, ct);

    private async Task<IActionResult> SaveAsync(int? n, bool isTeam, ScheduleRosterForm form, CancellationToken ct)
    {
        if (ModelState.IsValid)
        {
            var errors = await service.SaveAsync(n, isTeam, form, User, ct);
            if (errors.Count == 0)
            {
                TempData["ScheduleRosterSaved"] = true;
                return RedirectToAction(nameof(Index));
            }
            foreach (var error in errors) ModelState.AddModelError(error.Field, text[error.MessageKey]);
        }
        return await EditorAsync(form, isTeam, ct);
    }

    private async Task<IActionResult> EditorAsync(ScheduleRosterForm form, bool isTeam, CancellationToken ct)
    {
        form.IsTeam = isTeam;
        if (isTeam)
            form.People = await db.SchedulePeople.AsNoTracking().Where(p => p.IsActive || form.MemberNs.Contains(p.N))
                .OrderBy(p => p.Name).Select(p => new ScheduleRosterPerson(p.N, p.Name, p.IsActive)).ToListAsync(ct);
        return View("Edit", form);
    }
}
