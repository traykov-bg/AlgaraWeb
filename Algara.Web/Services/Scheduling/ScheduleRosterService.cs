using System.Data;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Unicode;
using Algara.Data.Data;
using Algara.Data.Models;
using Algara.Identity.Authorization;
using Algara.Identity.Data;
using Algara.Web.ViewModels.Admin;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Algara.Web.Services.Scheduling;

public sealed record RosterError(string Field, string MessageKey);

public sealed class ScheduleRosterService(ShopDbContext db, TimeProvider clock)
{
    private static readonly JsonSerializerOptions AuditJson = new()
    {
        Encoder = JavaScriptEncoder.Create(UnicodeRanges.BasicLatin, UnicodeRanges.Cyrillic)
    };

    public static List<RosterError> Validate(int? n, bool isTeam, ScheduleRosterForm form)
    {
        var errors = new List<RosterError>();
        if (string.IsNullOrWhiteSpace(form.Name) || form.Name.Trim().Length > 120)
            errors.Add(new(nameof(form.Name), "InvalidName"));
        if (n.HasValue && (form.Version?.Length != 12 ||
            !Convert.TryFromBase64String(form.Version, new byte[8], out var length) || length != 8))
            errors.Add(new("", "Stale"));
        if ((!isTeam && form.MemberNs.Count != 0) || form.MemberNs.Any(id => id <= 0) ||
            form.MemberNs.Distinct().Count() != form.MemberNs.Count)
            errors.Add(new(isTeam ? nameof(form.MemberNs) : "", "InvalidMembers"));
        return errors;
    }

    public async Task<List<RosterError>> SaveAsync(int? n, bool isTeam, ScheduleRosterForm form,
        ClaimsPrincipal actor, CancellationToken ct)
    {
        var errors = Validate(n, isTeam, form);
        if (errors.Count != 0) return errors;
        try
        {
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            await ScheduleWriteLock.AcquireAsync(db, ct);
            await using var identity = new IdentityDbContext(new DbContextOptionsBuilder<IdentityDbContext>()
                .UseSqlServer(db.Database.GetDbConnection()).Options);
            await identity.Database.UseTransactionAsync(transaction.GetDbTransaction(), ct);
            var access = new StaffAccessService(identity);
            if (!await access.HasPermissionAsync(actor, PermissionCatalog.Scheduling.View, ct) ||
                !await access.HasPermissionAsync(actor, PermissionCatalog.Scheduling.Manage, ct))
                return [new("", "Denied")];

            db.ChangeTracker.Clear();
            var audit = new PartnerCatalogChange { ActorId = actor.FindFirstValue(ClaimTypes.NameIdentifier)! };
            var error = isTeam ? await SaveTeamAsync(n, form, audit, ct) : await SavePersonAsync(n, form, audit, ct);
            if (error != null) return [error];
            if (audit.BeforeJson != audit.AfterJson)
            {
                audit.ActorName = await identity.Users.Where(u => u.Id == audit.ActorId).Select(u => u.DisplayName).SingleAsync(ct);
                audit.CreatedAtUtc = clock.GetUtcNow().UtcDateTime;
                db.PartnerCatalogChanges.Add(audit);
                await db.SaveChangesAsync(ct);
            }
            await transaction.CommitAsync(ct);
            return [];
        }
        catch (DbUpdateConcurrencyException) { db.ChangeTracker.Clear(); return [new("", "Stale")]; }
        catch (DbUpdateException ex) when (ex.InnerException is SqlException { Number: 2601 or 2627 })
        { db.ChangeTracker.Clear(); return [new(nameof(form.Name), "DuplicateName")]; }
        catch (SqlException ex) when (ex.Number is 1205 or 1222 or 51004)
        { db.ChangeTracker.Clear(); return [new("", "Busy")]; }
    }

    private async Task<RosterError?> SavePersonAsync(int? n, ScheduleRosterForm form, PartnerCatalogChange audit, CancellationToken ct)
    {
        var person = n.HasValue ? await db.SchedulePeople.SingleOrDefaultAsync(p => p.N == n, ct) : new SchedulePerson();
        if (person == null || n.HasValue && Convert.ToBase64String(person.RowVersion) != form.Version)
            return new("", "Stale");
        var name = form.Name!.Trim();
        if (await db.SchedulePeople.AnyAsync(p => p.Name == name && p.N != person.N, ct))
            return new(nameof(form.Name), "DuplicateName");

        audit.EntityType = "SchedulePerson";
        audit.BeforeJson = n.HasValue ? JsonSerializer.Serialize(new { person.Name, person.IsActive }, AuditJson) : null;
        person.Name = name;
        person.IsActive = form.IsActive;
        audit.AfterJson = JsonSerializer.Serialize(new { person.Name, person.IsActive }, AuditJson);
        if (!n.HasValue) db.SchedulePeople.Add(person);
        await db.SaveChangesAsync(ct);
        audit.EntityN = person.N;
        return null;
    }

    private async Task<RosterError?> SaveTeamAsync(int? n, ScheduleRosterForm form, PartnerCatalogChange audit, CancellationToken ct)
    {
        var team = n.HasValue ? await db.ScheduleTeams.Include(t => t.Members).SingleOrDefaultAsync(t => t.N == n, ct) : new ScheduleTeam();
        if (team == null || n.HasValue && Convert.ToBase64String(team.RowVersion) != form.Version)
            return new("", "Stale");
        var name = form.Name!.Trim();
        if (await db.ScheduleTeams.AnyAsync(t => t.Name == name && t.N != team.N, ct))
            return new(nameof(form.Name), "DuplicateName");
        var existing = team.Members.Select(m => m.PersonN).Order().ToArray();
        var additions = form.MemberNs.Except(existing).ToArray();
        if (additions.Length != 0 && await db.SchedulePeople.CountAsync(p => additions.Contains(p.N) && p.IsActive, ct) != additions.Length)
            return new(nameof(form.MemberNs), "InvalidMembers");

        audit.EntityType = "ScheduleTeam";
        audit.BeforeJson = n.HasValue ? JsonSerializer.Serialize(new { team.Name, team.IsActive, Members = existing }, AuditJson) : null;
        team.Name = name;
        team.IsActive = form.IsActive;
        var selected = form.MemberNs.Order().ToArray();
        audit.AfterJson = JsonSerializer.Serialize(new { team.Name, team.IsActive, Members = selected }, AuditJson);
        if (!n.HasValue) db.ScheduleTeams.Add(team);
        if (!existing.SequenceEqual(selected))
        {
            // Advance the team version even on a membership-only edit.
            if (n.HasValue) db.Entry(team).Property(t => t.Name).IsModified = true;
            db.ScheduleTeamMembers.RemoveRange(team.Members.Where(m => !selected.Contains(m.PersonN)).ToList());
            foreach (var id in additions) team.Members.Add(new ScheduleTeamMember { PersonN = id, Team = team });
        }
        await db.SaveChangesAsync(ct);
        audit.EntityN = team.N;
        return null;
    }
}
