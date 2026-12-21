using System.Data;
using System.Security.Claims;
using System.Text.Json;
using Algara.Data.Data;
using Algara.Data.Models;
using Algara.Identity.Authorization;
using Algara.Identity.Data;
using Algara.Web.ViewModels.Admin;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Algara.Web.Services;

public sealed record RegisterError(string Field, string Key);

public sealed class DocumentRegisterService(ShopDbContext db, TimeProvider clock)
{
    private IQueryable<Partner> Companies => db.Partners.AsNoTracking().Where(p => p.IsActive && p.N == p.CompanyPartnerN);

    public async Task<List<DocumentCompanyRow>> SearchAsync(string? query, CancellationToken ct)
    {
        if (PartnerCatalogRules.Key(query) is not { Length: >= 2 and <= 100 } term) return [];
        var code = PartnerCatalogRules.SearchCode(term)!;
        var eik = PartnerCatalogRules.SearchIdentifier(term)!;
        return await Companies.Where(p => p.NormalizedSiteName.Contains(term) || p.Code.Contains(code) ||
                p.RegistrationNumber != null && p.RegistrationNumber.Contains(eik))
            .OrderByDescending(p => p.RegistrationNumber == eik || p.Code == code)
            .ThenByDescending(p => p.NormalizedSiteName.StartsWith(term)).ThenBy(p => p.SiteName).ThenBy(p => p.N)
            .Take(10).Select(p => new DocumentCompanyRow(p.N, p.SiteName, p.RegistrationNumber, p.Code)).ToListAsync(ct);
    }

    public async Task<DocumentRegisterSettings> LoadAsync(bool canCreateStore, CancellationToken ct)
    {
        var register = await db.OwnCompanyRegisters.AsNoTracking().SingleAsync(r => r.N == OwnCompanyRegister.SingletonN, ct);
        var version = Convert.ToBase64String(register.RowVersion);
        var result = new DocumentRegisterSettings
        {
            CanCreateStore = canCreateStore,
            OwnCompany = new() { CompanyN = register.CompanyN, Version = version },
            NewStore = new() { CompanyN = register.CompanyN, Version = version },
            InitialInvoice = new() { CompanyN = register.CompanyN, Version = version },
            DocumentTypes = await db.DocumentTypes.OrderBy(t => t.N)
                .Select(t => new RegisterTypeRow(t.N, t.Name, t.Direction == DocumentDirection.Incoming, null)).ToListAsync(ct),
            InvoiceTypes = await db.InvoiceTypes.OrderBy(t => t.N)
                .Select(t => new RegisterTypeRow(t.N, t.Name, t.Direction == DocumentDirection.Incoming, t.InvoiceNumberN)).ToListAsync(ct)
        };
        if (register.CompanyN is not int companyN) return result;
        result.Company = await Companies.Where(p => p.N == companyN)
            .Select(p => new DocumentCompanyRow(p.N, p.SiteName, p.RegistrationNumber, p.Code)).SingleOrDefaultAsync(ct);
        if (result.Company == null) return result;
        result.Stores = await (from store in db.Stores
                               join counter in db.DocumentNumbers on store.N equals counter.StoreN into counters
                               from numbers in counters.DefaultIfEmpty()
                               where store.Partner.CompanyPartnerN == companyN
                               orderby store.Partner.SiteName, store.N
                               select new DocumentStoreRow(store.N, store.Partner.SiteName, store.Partner.Code,
                                   store.Partner.City, store.Partner.Address, (long?)numbers.InNumber, (long?)numbers.OutNumber,
                                   store.StoreType, store.IncludeInAvailability)).ToListAsync(ct);
        result.InvoiceNumbers = await db.InvoiceNumbers.Where(n => n.CompanyN == companyN).OrderBy(n => n.N)
            .Select(n => new InvoiceNumberRow(n.N, n.LastNumber)).ToListAsync(ct);
        result.MissingSeries = InvoiceNumber.Series.Except(result.InvoiceNumbers.Select(c => c.Series)).Any();
        return result;
    }

    public Task<RegisterError?> SelectAsync(OwnCompanyForm form, ClaimsPrincipal actor, CancellationToken ct)
        => WriteAsync(form.CompanyN, form.Version, actor, ct, async (register, company, audit) =>
        {
            if (register.CompanyN == company.N) return null;
            // Orders do not carry a stock owner. Never move an open order from a
            // warehouse ledger to catalogue deductions or to another company's stock.
            if (await db.WarehouseActivations.AnyAsync(a => a.CompanyN == company.N || a.CompanyN == register.CompanyN, ct) &&
                (await db.Orders.AnyAsync(o => o.Status == OrderStatus.Confirmed, ct) ||
                 await WarehouseAvailability.Pending(db, clock.GetUtcNow().UtcDateTime).AnyAsync(ct)))
                return new("CompanyN", "WarehouseOrdersOpen");
            var existing = await db.InvoiceNumbers.Where(c => c.CompanyN == company.N).Select(c => c.N).ToListAsync(ct);
            if (existing.Count == 0 && !await db.PartnerCatalogChanges.AnyAsync(
                    c => c.EntityType == "OwnCompany" && c.EntityN == company.N, ct))
            {
                foreach (var series in InvoiceNumber.Series)
                    db.InvoiceNumbers.Add(new InvoiceNumber { CompanyN = company.N, N = series });
            }
            else if (InvoiceNumber.Series.Except(existing).Any()) return new("CompanyN", "MissingCounter");
            var previous = register.CompanyN;
            register.CompanyN = company.N;
            audit.EntityType = "OwnCompany";
            audit.EntityN = company.N;
            audit.BeforeJson = JsonSerializer.Serialize(new { CompanyN = previous });
            audit.AfterJson = JsonSerializer.Serialize(new { register.CompanyN });
            return null;
        }, selecting: true);

    public static RegisterError? ValidateStore(NewStoreForm form)
    {
        if (PartnerCatalogRules.Key(form.Name) is not { Length: <= 400 } ||
            PartnerCatalogRules.Text(form.Name)!.Length > 400)
            return new("Name", "InvalidStoreName");
        if (PartnerCatalogRules.Text(form.City)?.Length > 150) return new("City", "InvalidStoreAddress");
        if (PartnerCatalogRules.Text(form.Address)?.Length > 1500) return new("Address", "InvalidStoreAddress");
        if (!Enum.IsDefined(form.StoreType)) return new("StoreType", "InvalidStoreType");
        return null;
    }

    public Task<RegisterError?> CreateStoreAsync(NewStoreForm form, ClaimsPrincipal actor, CancellationToken ct)
        => WriteAsync(form.CompanyN, form.Version, actor, ct, async (_, company, audit) =>
        {
            if (ValidateStore(form) is { } error) return error;
            var key = PartnerCatalogRules.Key(form.Name)!;
            if (await db.Partners.AnyAsync(p => p.NormalizedSiteName == key, ct))
                return new("Name", "DuplicateStore");

            var site = new Partner
            {
                CompanyPartnerN = company.N, GroupN = company.GroupN,
                SiteName = PartnerCatalogRules.Text(form.Name)!, NormalizedSiteName = key,
                City = PartnerCatalogRules.Text(form.City), Address = PartnerCatalogRules.Text(form.Address),
                Code = await PartnerCodes.NextAsync(db, ct)
            };
            db.Partners.Add(site);
            await db.SaveChangesAsync(ct);
            db.Stores.Add(new Store { N = site.N, StoreType = form.StoreType, IncludeInAvailability = form.IncludeInAvailability });
            db.DocumentNumbers.Add(new DocumentNumber { StoreN = site.N });
            audit.EntityType = "Store";
            audit.EntityN = site.N;
            audit.AfterJson = JsonSerializer.Serialize(new { site.CompanyPartnerN, site.Code, site.SiteName, site.City, site.Address,
                form.StoreType, form.IncludeInAvailability });
            return null;
        }, creatingStore: true);

    public static RegisterError? ValidateStoreSettings(EditStoreForm form)
    {
        if (form.StoreType is not { } type || !Enum.IsDefined(type)) return new("StoreType", "InvalidStoreType");
        if (form.StoreN <= 0 || !form.IncludeInAvailability.HasValue || !form.OriginalIncludeInAvailability.HasValue ||
            form.OriginalStoreType is not { } original || !Enum.IsDefined(original))
            return new("StoreN", "InvalidStoreSettings");
        return null;
    }

    public Task<RegisterError?> UpdateStoreAsync(EditStoreForm form, ClaimsPrincipal actor, CancellationToken ct)
        => WriteAsync(form.CompanyN, form.Version, actor, ct, async (_, company, audit) =>
        {
            if (ValidateStoreSettings(form) is { } error) return error;
            var store = await db.Stores.SingleOrDefaultAsync(s => s.N == form.StoreN &&
                s.Partner.CompanyPartnerN == company.N, ct);
            if (store == null || store.StoreType != form.OriginalStoreType ||
                store.IncludeInAvailability != form.OriginalIncludeInAvailability) return new("StoreN", "StaleStore");
            if (store.StoreType == form.StoreType && store.IncludeInAvailability == form.IncludeInAvailability)
                return null;

            string Snapshot() => JsonSerializer.Serialize(new { store.StoreType, store.IncludeInAvailability });
            audit.EntityType = "Store";
            audit.EntityN = store.N;
            audit.BeforeJson = Snapshot();
            store.StoreType = form.StoreType!.Value;
            store.IncludeInAvailability = form.IncludeInAvailability!.Value;
            audit.AfterJson = Snapshot();
            return null;
        });

    public static RegisterError? ValidateInitialNumber(InitialInvoiceForm form)
    {
        if (form.Series is not int series || !InvoiceNumber.Series.Contains(series)) return new("Series", "InvalidSeries");
        if (form.LastNumber is null or <= 0 || series == InvoiceNumber.Issued && form.LastNumber > InvoiceNumber.MaxIssuedNumber)
            return new("LastNumber", "InvalidInitialNumber");
        return null;
    }

    public Task<RegisterError?> InitializeAsync(InitialInvoiceForm form, ClaimsPrincipal actor, CancellationToken ct)
        => WriteAsync(form.CompanyN, form.Version, actor, ct, async (_, company, audit) =>
        {
            if (ValidateInitialNumber(form) is { } error) return error;
            var counter = await db.InvoiceNumbers.SingleOrDefaultAsync(c => c.CompanyN == company.N && c.N == form.Series, ct);
            if (counter == null) return new("Series", "InvalidSeries");
            if (counter.LastNumber != 0) return new("Series", "SeriesAlreadyStarted");
            audit.EntityType = "InvoiceNumber";
            audit.EntityN = company.N;
            audit.BeforeJson = JsonSerializer.Serialize(new { counter.N, counter.LastNumber });
            counter.LastNumber = form.LastNumber!.Value;
            audit.AfterJson = JsonSerializer.Serialize(new { counter.N, counter.LastNumber });
            return null;
        });

    // Recheck permissions and the selected titular under the same locks as partner edits.
    private async Task<RegisterError?> WriteAsync(int? companyN, string? version, ClaimsPrincipal actor, CancellationToken ct,
        Func<OwnCompanyRegister, Partner, PartnerCatalogChange, Task<RegisterError?>> change,
        bool selecting = false, bool creatingStore = false)
    {
        try
        {
            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            await db.Database.ExecuteSqlRawAsync("""
                DECLARE @r int;
                EXEC @r=sys.sp_getapplock @Resource=N'Algara.AccessManagement', @LockMode='Exclusive', @LockOwner='Transaction', @LockTimeout=15000;
                IF @r<0 THROW 51004, 'Settings busy.', 1;
                EXEC @r=sys.sp_getapplock @Resource=N'Algara.PartnerCatalog', @LockMode='Exclusive', @LockOwner='Transaction', @LockTimeout=15000;
                IF @r<0 THROW 51004, 'Partner catalog busy.', 1;
                """, ct);
            await using var identity = new IdentityDbContext(new DbContextOptionsBuilder<IdentityDbContext>()
                .UseSqlServer(db.Database.GetDbConnection()).Options);
            await identity.Database.UseTransactionAsync(tx.GetDbTransaction(), ct);
            var access = new StaffAccessService(identity);
            if (!await access.HasPermissionAsync(actor, PermissionCatalog.Settings.Manage, ct) ||
                !await access.HasPermissionAsync(actor, PermissionCatalog.Partners.View, ct) ||
                creatingStore && !await access.HasPermissionAsync(actor, PermissionCatalog.Partners.Create, ct))
                return new("Version", "Denied");

            db.ChangeTracker.Clear();
            var register = await db.OwnCompanyRegisters.SingleAsync(r => r.N == OwnCompanyRegister.SingletonN, ct);
            if (version != Convert.ToBase64String(register.RowVersion) || !selecting && companyN != register.CompanyN)
                return new("Version", "StaleRegister");
            var company = await Companies.SingleOrDefaultAsync(p => p.N == companyN, ct);
            if (company == null) return new("CompanyN", "InvalidCompany");

            var actorId = actor.FindFirstValue(ClaimTypes.NameIdentifier)!;
            var audit = new PartnerCatalogChange
            {
                ActorId = actorId, ActorName = await identity.Users.Where(u => u.Id == actorId).Select(u => u.DisplayName).SingleAsync(ct),
                CreatedAtUtc = clock.GetUtcNow().UtcDateTime
            };
            if (await change(register, company, audit) is { } error) return error;
            if (audit.EntityType.Length != 0)
            {
                db.PartnerCatalogChanges.Add(audit);
                await db.SaveChangesAsync(ct);
            }
            await tx.CommitAsync(ct);
            return null;
        }
        catch (DbUpdateConcurrencyException) { db.ChangeTracker.Clear(); return new("Version", "StaleRegister"); }
        catch (DbUpdateException) { db.ChangeTracker.Clear(); return new("Version", "SaveFailed"); }
        catch (SqlException ex) when (ex.Number is 1205 or 1222 or 51004)
        { db.ChangeTracker.Clear(); return new("Version", "SaveFailed"); }
    }
}
