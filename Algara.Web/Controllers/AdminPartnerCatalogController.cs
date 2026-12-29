using Algara.Data.Data;
using Algara.Web.Services.Checkout;
using Algara.Web.Authorization;
using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Serialization;
using Algara.Data.Models;
using Algara.Web.ViewModels.Admin;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace Algara.Web.Controllers;

public partial class AdminController
{
    // Bookmarks use the former Companies key space. A Partner with the same N may be unrelated.
    [HttpGet("companies")]
    [RequirePermission("Companies.View")]
    public IActionResult Companies(string? search = null, bool? active = null, int page = 1)
        => RedirectToAction(nameof(Partners), new { search, active, page, kind = "firm", all = true });

    [HttpGet("companies/{n:int}")]
    [RequirePermission("Companies.View")]
    public Task<IActionResult> CompanyDetails([FromRoute] int n) => LegacyCompany(n, nameof(PartnerDetails));

    [HttpGet("companies/{n:int}/edit")]
    [RequirePermission("Companies.View", "Companies.Edit")]
    public Task<IActionResult> CompanyEdit([FromRoute] int n) => LegacyCompany(n, nameof(PartnerEdit));

    [HttpGet("companies/create")]
    [RequirePermission("Companies.View", "Companies.Create")]
    public IActionResult CompanyCreate() => RedirectToAction(nameof(PartnerCreate), new { isCompany = true });

    private async Task<IActionResult> LegacyCompany(int companyN, string action)
        => await MappedCompanyN(companyN) is int partnerN ? RedirectToAction(action, new { n = partnerN }) : NotFound();

    private async Task<int?> MappedCompanyN(int companyN)
    {
        var mapped = await _shopDb.PartnerCatalogChanges
            .Where(c => c.EntityType == "CompanyMap" && c.EntityN == companyN)
            .Select(c => c.AfterJson).SingleOrDefaultAsync(HttpContext.RequestAborted);
        return int.TryParse(mapped, out var partnerN) ? partnerN : null;
    }

    [HttpGet("partners")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    [RequirePermission("Partners.View")]
    public async Task<IActionResult> Partners(string? search = null, bool? active = null,
        int? companyN = null, int? groupN = null, bool? all = null, bool includeChildren = false, int page = 1,
        string? kind = null, int? partnerN = null, int? companyPartnerN = null)
    {
        if (companyN.HasValue)
        {
            if (companyPartnerN.HasValue) return BadRequest();
            companyPartnerN = companyN == -1 ? -1 : await MappedCompanyN(companyN.Value);
            if (!companyPartnerN.HasValue) return NotFound();
        }
        search = PartnerCatalogRules.Text(search);
        // A manual opt-out applies to this search only. Keep the group as the return destination.
        if (search == null && all == false) all = null;
        var catalog = new PartnerListModel
        {
            Search = search, All = all, Active = active, CompanyPartnerN = companyPartnerN, IncludeChildren = includeChildren,
            Kind = kind, SelectedPartnerN = partnerN,
            MoveSelectionKey = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
                System.Text.Encoding.UTF8.GetBytes(User.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty)))
        };
        var key = PartnerCatalogRules.Key(search);
        var identifier = PartnerCatalogRules.SearchIdentifier(search);
        var code = PartnerCatalogRules.SearchCode(search);
        if (!groupN.HasValue && !catalog.ShowAll && partnerN is int selected)
        {
            // A direct link from a site follows its owner even if the owner has since moved.
            groupN = await _shopDb.Partners.Where(p => p.N == selected)
                .Select(p => (int?)p.GroupN).SingleOrDefaultAsync(HttpContext.RequestAborted);
            if (!groupN.HasValue) return NotFound();
        }
        PartnerCatalogRules.TryPartnerPhone(search, out var phone);
        var groups = await _shopDb.PartnerGroups.AsNoTracking().ToListAsync();
        if (groupN.HasValue && !groups.Any(g => g.N == groupN))
        {
            if (!catalog.ShowAll) return NotFound();
            groupN = null;
        }
        var query = _shopDb.Partners.AsNoTracking();
        if (active.HasValue) query = query.Where(p => p.IsActive == active);
        if (companyPartnerN == -1) query = query.Where(p => p.CompanyPartnerN == null);
        else if (companyPartnerN.HasValue) query = query.Where(p => p.CompanyPartnerN == companyPartnerN);
        query = kind switch
        {
            "person" => query.Where(p => p.CompanyPartnerN == null),
            "firm" => query.Where(p => p.CompanyPartnerN == p.N),
            "site" => query.Where(p => p.CompanyPartnerN.HasValue && p.CompanyPartnerN != p.N),
            _ => query
        };
        if (search != null) query = query.Where(p => p.Code.Contains(code!) ||
            p.NormalizedSiteName.Contains(key!) ||
            (p.Phone != null && (p.Phone.Contains(search) || (phone != null && p.Phone == phone))) ||
            (p.Email != null && p.Email.Contains(search)) || (p.ContactPerson != null && p.ContactPerson.Contains(search)) ||
            (p.City != null && p.City.Contains(search)) || (p.Address != null && p.Address.Contains(search)) ||
            (p.Company != null && (p.Company.SiteName.Contains(search) ||
                (p.Company.RegistrationNumber != null && p.Company.RegistrationNumber.Contains(identifier!)) ||
                (p.Company.VatNumber != null && p.Company.VatNumber.Contains(identifier!)))));
        var directCounts = await query.GroupBy(p => p.GroupN).Select(g => new { N = g.Key, Count = g.Count() })
            .ToDictionaryAsync(c => c.N, c => c.Count);
        if (!catalog.ShowAll && groupN is int group)
        {
            var ids = includeChildren ? PartnerCatalogRules.Descendants(groups, group) : [group];
            query = query.Where(p => ids.Contains(p.GroupN));
        }
        var total = await query.CountAsync();
        const int pageSize = 20;
        var pages = Math.Max(1, (int)Math.Ceiling(total / (double)pageSize));
        const string collation = "Cyrillic_General_CI_AS";
        if (partnerN.HasValue && search == null)
        {
            // After a write, keep the selected partner visible even in a multi-page group.
            var name = await query.Where(p => p.N == partnerN).Select(p => p.SiteName).SingleOrDefaultAsync();
            if (name != null)
            {
                var before = await query.CountAsync(p => EF.Functions.Collate(p.SiteName, collation).CompareTo(name) < 0 ||
                    (EF.Functions.Collate(p.SiteName, collation) == name && p.N < partnerN));
                page = before / pageSize + 1;
            }
        }
        page = Math.Clamp(page, 1, pages);
        var items = await query.Include(p => p.Company)
            .OrderByDescending(p => code != null && p.Code == code)
            .ThenByDescending(p => identifier != null && p.Company != null && p.Company.RegistrationNumber == identifier)
            .ThenBy(p => EF.Functions.Collate(p.SiteName, collation)).ThenBy(p => p.N)
            .Skip((page - 1) * pageSize).Take(pageSize).ToListAsync();
        var companies = items.Where(p => p.IsCompany).Select(p => p.N).ToArray();
        // Expansion is independent of the selected group. Only direct members count towards paging and moves.
        List<Partner> sites = companies.Length == 0 ? [] : await SitesOf(companies).ToListAsync();
        catalog.GroupN = groupN;
        catalog.Page = page;
        catalog.TotalPages = pages;
        catalog.Total = total;
        catalog.Items = items;
        catalog.Sites = sites.GroupBy(p => p.CompanyPartnerN!.Value).ToDictionary(g => g.Key, g => g.ToList());
        catalog.Groups = PartnerGroupRow.BuildTree(groups, directCounts);
        catalog.Companies = await CompanyChoices();
        return View(catalog);
    }

    private IQueryable<Partner> SitesOf(int[] companies) => _shopDb.Partners.AsNoTracking()
        .Where(p => p.CompanyPartnerN.HasValue && p.N != p.CompanyPartnerN && companies.Contains(p.CompanyPartnerN.Value))
        .OrderBy(p => EF.Functions.Collate(p.SiteName, "Cyrillic_General_CI_AS")).ThenBy(p => p.N);

    [HttpGet("partners/create")]
    [RequirePermission("Partners.View", "Partners.Create")]
    public async Task<IActionResult> PartnerCreate(int groupN = 0, int? companyN = null, bool isCompany = false, int? companyPartnerN = null)
    {
        if (companyN.HasValue)
        {
            if (companyPartnerN.HasValue) return BadRequest();
            companyPartnerN = await MappedCompanyN(companyN.Value);
            if (!companyPartnerN.HasValue) return NotFound();
        }
        if (!await _shopDb.PartnerGroups.AnyAsync(g => g.N == groupN)) return NotFound();
        if (isCompany && !await CanCreateCompany()) return Forbid();
        if (companyPartnerN.HasValue && (isCompany || !await _shopDb.Partners.AnyAsync(
                p => p.N == companyPartnerN && p.CompanyPartnerN == p.N && p.IsActive))) return NotFound();
        var form = new PartnerForm
        {
            GroupN = groupN, CompanyPartnerN = companyPartnerN, IsCompany = isCompany, CountryCode = "BG", RegistrationType = "EIK"
        };
        await PartnerChoices(form);
        return View("PartnerEdit", form);
    }

    [HttpGet("partners/{n:int}")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    [RequirePermission("Partners.View")]
    public async Task<IActionResult> PartnerDetails([FromRoute] int n, int linkedPage = 1)
    {
        var partner = await _shopDb.Partners.AsNoTracking().Include(p => p.Company).Include(p => p.Group)
            .SingleOrDefaultAsync(p => p.N == n, HttpContext.RequestAborted);
        if (partner == null) return NotFound();
        var accounts = new PartnerForm { N = n, LinkedAccountsPage = Math.Clamp(linkedPage, 1, 100000) };
        await LoadPartnerRoles(accounts);
        await PartnerAccounts(accounts);
        if (await CanAsync("Partners.Edit") && (!partner.IsCompany || await CanEditCompany()))
            await CatalogHistory(accounts, "Partner");
        return View(new PartnerDetailsModel(partner, accounts)
        {
            Sites = partner.IsCompany ? await SitesOf([partner.N]).Include(p => p.Group).ToListAsync(HttpContext.RequestAborted) : []
        });
    }

    [HttpGet("partners/{n:int}/edit")]
    [RequirePermission("Partners.View", "Partners.Edit")]
    public async Task<IActionResult> PartnerEdit([FromRoute] int n, int linkedPage = 1)
    {
        var p = await _shopDb.Partners.AsNoTracking().SingleOrDefaultAsync(p => p.N == n);
        if (p == null) return NotFound();
        if (p.IsCompany && !await CanEditCompany()) return Forbid();
        var form = new PartnerForm
        {
            N = n, RowVersion = Convert.ToBase64String(p.RowVersion), Code = p.Code, SiteName = p.SiteName,
            IsCompany = p.IsCompany, CompanyPartnerN = p.IsCompany ? null : p.CompanyPartnerN,
            CountryCode = p.CountryCode ?? "BG", RegistrationType = p.RegistrationType ?? "EIK",
            RegistrationNumber = p.RegistrationNumber, VatNumber = p.VatNumber,
            GroupN = p.GroupN, Phone = p.Phone, Email = p.Email, ContactPerson = p.ContactPerson,
            City = p.City, Address = p.Address, Notes = p.Notes, IsActive = p.IsActive,
            TransferIban = p.TransferIban, TransferRecipient = p.TransferRecipient,
            TransferBank = p.TransferBank, TransferBic = p.TransferBic,
            LinkedAccountsPage = Math.Clamp(linkedPage, 1, 100000)
        };
        await PartnerChoices(form);
        await CatalogHistory(form, "Partner");
        return View(form);
    }

    [HttpPost("partners/create"), ValidateAntiForgeryToken]
    [RequirePermission("Partners.View", "Partners.Create")]
    public Task<IActionResult> PartnerCreate(PartnerForm form)
    {
        form.N = null;
        return SavePartner(form);
    }

    [HttpPost("partners/{n:int}/edit"), ValidateAntiForgeryToken]
    [RequirePermission("Partners.View", "Partners.Edit")]
    public Task<IActionResult> PartnerEdit([FromRoute] int n, PartnerForm form)
        => form.N != n ? Task.FromResult<IActionResult>(BadRequest()) : SavePartner(form);

    private Task<IActionResult> SavePartner(PartnerForm form) => SaveCatalog<Partner, PartnerForm>(form,
        "Partner", "PartnerEdit", "Partners", "Code", async existing =>
        {
            if (!await _shopDb.PartnerGroups.AnyAsync(g => g.N == form.GroupN))
                ModelState.AddModelError(nameof(form.GroupN), "Групата не съществува.");
            var currentCompanyN = existing?.CompanyPartnerN;
            // Editing a customer must never make that account the checkout beneficiary.
            if (form.TransferFieldsPresent && existing != null &&
                await _shopDb.OwnCompanyRegisters.AnyAsync(r => r.CompanyN == existing.N) &&
                !await CanAsync("Settings.Manage"))
                ModelState.AddModelError("", "За промяна на сметката на собствената фирма е нужно право за управление на настройките.");
            var changedOwner = existing != null && currentCompanyN != (form.IsCompany ? existing.N : form.CompanyPartnerN);
            if (existing != null && (changedOwner || existing.IsActive != form.IsActive))
            {
                // Recheck under the catalog lock, even if the form predates the register change.
                await LoadPartnerRoles(form);
                if (form.IsStore)
                    ModelState.AddModelError(string.Empty, "Фирмата и активността на склад не могат да се променят от „Контрагенти“.");
                if (form.IsOwnCompany && (!form.IsCompany || !form.IsActive))
                    ModelState.AddModelError(string.Empty, "Избраната собствена фирма трябва да остане активен титуляр. Първо сменете фирмата в „Служебни регистри“.");
            }
            if (form.CompanyPartnerN.HasValue && !await _shopDb.Partners.AnyAsync(
                    c => c.N == form.CompanyPartnerN && c.CompanyPartnerN == c.N && (c.IsActive || c.N == currentCompanyN)))
                ModelState.AddModelError(nameof(form.CompanyPartnerN), "Изберете съществуваща активна фирма титуляр.");
            // Account linking takes the same catalog lock. Never transfer existing access to a new owner.
            if (existing != null && changedOwner &&
                await _shopDb.ActivePartnerLinks().AnyAsync(l => l.PartnerN == existing.N))
                ModelState.AddModelError(nameof(form.CompanyPartnerN), "Първо прекратете връзките с профили, за да смените титуляря или вида на контрагента.");
            if (existing != null && (form.IsCompany || form.CompanyPartnerN.HasValue) &&
                await RetailPartnerRegistry.Assigned(_shopDb).AnyAsync(p => p.N == existing.N))
                ModelState.AddModelError(nameof(form.CompanyPartnerN), "Първо сменете „Клиент на дребно“ в служебните регистри.");
            if (existing?.IsCompany == true && !form.IsCompany && !form.IsOwnCompany)
            {
                if (await _shopDb.InvoiceNumbers.AnyAsync(c => c.CompanyN == existing.N))
                    ModelState.AddModelError(nameof(form.IsCompany), "За тази фирма има запазена номерация на документи и тя трябва да остане титуляр.");
                else if (await _shopDb.Partners.AnyAsync(p => p.CompanyPartnerN == existing.N && p.N != existing.N))
                    ModelState.AddModelError(nameof(form.IsCompany), "Фирмата има обекти. Първо ги прехвърлете към друг титуляр.");
                else if (!form.ConfirmCompanyRemoval)
                    ModelState.AddModelError(nameof(form.ConfirmCompanyRemoval), "Потвърдете премахването на фирмените реквизити.");
            }
            if (form.IsCompany && PartnerCatalogRules.Identifier(form.RegistrationNumber) is string number)
            {
                var country = form.CountryCode!.ToUpperInvariant();
                if (await _shopDb.Partners.AnyAsync(p => p.N != (form.N ?? 0) && p.CountryCode == country &&
                    p.RegistrationType == form.RegistrationType && p.RegistrationNumber == number))
                    ModelState.AddModelError(nameof(form.RegistrationNumber), "Вече има фирма с този регистрационен номер, вид и държава. Проверете и неактивните фирми.");
            }
            var site = PartnerCatalogRules.Key(form.SiteName);
            PartnerCatalogRules.TryPartnerPhone(form.Phone, out var phone);
            if (await _shopDb.Partners.AnyAsync(p => p.N != (form.N ?? 0) && p.NormalizedSiteName == site))
                ModelState.AddModelError(nameof(form.SiteName), "Вече има контрагент с това име. Проверете и неактивните контрагенти.");
            var code = form.Code?.Trim();
            if (string.IsNullOrEmpty(code) && existing != null) code = existing.Code;
            if (!string.IsNullOrEmpty(code) && await _shopDb.Partners.AnyAsync(p => p.N != (form.N ?? 0) && p.Code == code))
                ModelState.AddModelError(nameof(form.Code), "Вече има контрагент с този код.");
            if (ModelState.IsValid && string.IsNullOrEmpty(code))
                code = await PartnerCodes.NextAsync(_shopDb, HttpContext.RequestAborted);
            return () =>
            {
                var p = existing ?? new Partner();
                p.Code = code!;
                p.SiteName = PartnerCatalogRules.Text(form.SiteName)!;
                p.NormalizedSiteName = site!;
                if (existing != null || !form.IsCompany) AssignCompany(p, form);
                p.GroupN = form.GroupN;
                p.Phone = phone;
                p.Email = PartnerCatalogRules.Text(form.Email);
                p.ContactPerson = PartnerCatalogRules.Text(form.ContactPerson);
                p.City = PartnerCatalogRules.Text(form.City);
                p.Address = PartnerCatalogRules.Text(form.Address);
                p.Notes = form.Notes?.Trim();
                if (form.TransferFieldsPresent)
                {
                    p.TransferRecipient = PartnerCatalogRules.Text(form.TransferRecipient);
                    p.TransferBank = PartnerCatalogRules.Text(form.TransferBank);
                    p.TransferBic = PartnerCatalogRules.Text(form.TransferBic)?.ToUpperInvariant();
                    p.TransferIban = PartnerCatalogRules.Text(TransferAccount.Normalize(form.TransferIban));
                }
                p.IsActive = form.IsActive;
                return p;
            };
        }, PartnerChoices);

    [HttpGet("partner-groups")]
    [RequirePermission("Partners.View")]
    public IActionResult PartnerGroups() => RedirectToAction(nameof(Partners));

    [HttpGet("partner-groups/create")]
    [RequirePermission("Partners.View", "PartnerGroups.View", "PartnerGroups.Create")]
    public async Task<IActionResult> PartnerGroupCreate(int parentN = 0)
    {
        var form = new PartnerGroupForm { ParentN = parentN };
        await GroupChoices(form);
        return View("PartnerGroupEdit", form);
    }

    [HttpGet("partner-groups/{n:int}/edit")]
    [RequirePermission("Partners.View", "PartnerGroups.View", "PartnerGroups.Edit")]
    public async Task<IActionResult> PartnerGroupEdit([FromRoute] int n)
    {
        var g = await _shopDb.PartnerGroups.AsNoTracking().SingleOrDefaultAsync(g => g.N == n);
        if (g == null) return NotFound();
        var form = new PartnerGroupForm { N = n, Name = g.Name, ParentN = g.ParentN, RowVersion = Convert.ToBase64String(g.RowVersion) };
        await GroupChoices(form);
        await CatalogHistory(form, "Group");
        return View(form);
    }

    [HttpPost("partner-groups/create"), ValidateAntiForgeryToken]
    [RequirePermission("Partners.View", "PartnerGroups.View", "PartnerGroups.Create")]
    public Task<IActionResult> PartnerGroupCreate(PartnerGroupForm form)
    {
        form.N = null;
        return SavePartnerGroup(form);
    }

    [HttpPost("partner-groups/{n:int}/edit"), ValidateAntiForgeryToken]
    [RequirePermission("Partners.View", "PartnerGroups.View", "PartnerGroups.Edit")]
    public Task<IActionResult> PartnerGroupEdit([FromRoute] int n, PartnerGroupForm form)
        => form.N != n ? Task.FromResult<IActionResult>(BadRequest()) : SavePartnerGroup(form);

    private Task<IActionResult> SavePartnerGroup(PartnerGroupForm form) => SaveCatalog<PartnerGroup, PartnerGroupForm>(form,
        "Group", "PartnerGroupEdit", "Partners", "Name", async existing =>
        {
            var groups = await _shopDb.PartnerGroups.AsNoTracking().ToListAsync();
            if (form.N == 0 && form.ParentN.HasValue)
                ModelState.AddModelError(nameof(form.ParentN), "Основната група не може да се премества.");
            if (form.N != 0 && !form.ParentN.HasValue)
                ModelState.AddModelError(nameof(form.ParentN), "Изберете родителска група.");
            if (form.ParentN.HasValue && !groups.Any(g => g.N == form.ParentN))
                ModelState.AddModelError(nameof(form.ParentN), "Родителската група не съществува.");
            if (PartnerCatalogRules.WouldCreateCycle(groups, form.N ?? -1, form.ParentN))
                ModelState.AddModelError(nameof(form.ParentN), "Група не може да се премества в себе си или в своя подгрупа.");
            var key = PartnerCatalogRules.Key(form.Name)!;
            if (groups.Any(g => g.N != (form.N ?? -1) && g.ParentN == form.ParentN && g.NormalizedName == key))
                ModelState.AddModelError(nameof(form.Name), "В това ниво вече има група с това име.");
            return () =>
            {
                var g = existing ?? new PartnerGroup();
                g.Name = PartnerCatalogRules.Text(form.Name)!;
                g.NormalizedName = key;
                g.ParentN = form.ParentN;
                return g;
            };
        }, GroupChoices);

    private async Task<IActionResult> SaveCatalog<TEntity, TForm>(TForm form, string entityType, string editView,
        string listAction, string touchProperty, Func<TEntity?, Task<Func<TEntity>>> prepare, Func<TForm, Task> choices)
        where TEntity : class, new() where TForm : CatalogEditForm
    {
        var actor = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrEmpty(actor)) return Forbid();
        if (ModelState.IsValid)
        {
            await using var transaction = await _shopDb.Database.BeginTransactionAsync();
            try
            {
                await LockPartnerCatalog();
                var existing = form.N.HasValue ? await _shopDb.Set<TEntity>().FindAsync(form.N.Value) : null;
                if (form.N.HasValue && existing == null) return NotFound();
                if (form is PartnerForm partnerForm)
                {
                    var previous = existing as Partner;
                    if (previous?.IsCompany == true)
                    {
                        if (!await CanEditCompany()) return Forbid();
                        if (!partnerForm.IsCompany && !await CanAsync("Companies.Deactivate")) return Forbid();
                    }
                    else if (partnerForm.IsCompany && !await CanCreateCompany()) return Forbid();
                    if (partnerForm.IsActive != (previous?.IsActive ?? true) &&
                        (!await CanAsync("Partners.Deactivate") ||
                         ((partnerForm.IsCompany || previous?.IsCompany == true) && !await CanAsync("Companies.Deactivate"))))
                        return Forbid();
                    if (previous != null && previous.GroupN != partnerForm.GroupN && !await CanAsync("Partners.Move"))
                        return Forbid();
                }
                if (existing is PartnerGroup previousGroup && form is PartnerGroupForm groupForm &&
                    previousGroup.ParentN != groupForm.ParentN && !await CanAsync("PartnerGroups.Move")) return Forbid();
                if (existing != null)
                {
                    var current = (byte[])_shopDb.Entry(existing).Property("RowVersion").CurrentValue!;
                    var posted = new byte[8];
                    if (form.RowVersion == null || !Convert.TryFromBase64String(form.RowVersion, posted, out var length) ||
                        length != 8 || !current.SequenceEqual(posted))
                        ModelState.AddModelError(string.Empty, "Записът е променен от друг служител. Отворете го отново и нанесете промените върху актуалните данни.");
                }
                if (ModelState.IsValid)
                {
                    var apply = await prepare(existing);
                    if (ModelState.IsValid)
                    {
                        var before = existing == null ? null : CatalogSnapshot(existing);
                        var entity = apply();
                        if (existing == null) _shopDb.Add(entity);
                        else _shopDb.Entry(entity).Property(touchProperty).IsModified = true;
                        await _shopDb.SaveChangesAsync();
                        // SQL Server allocates the identity on insert. Complete the self-link before auditing or committing.
                        if (existing == null && entity is Partner created && form is PartnerForm { IsCompany: true } titular)
                        {
                            AssignCompany(created, titular);
                            await _shopDb.SaveChangesAsync();
                        }
                        var id = (int)_shopDb.Entry(entity).Property("N").CurrentValue!;
                        _shopDb.PartnerCatalogChanges.Add(new PartnerCatalogChange
                        {
                            EntityType = entityType, EntityN = id, ActorId = actor, ActorName = User.Identity?.Name ?? actor,
                            CreatedAtUtc = DateTime.UtcNow, BeforeJson = before, AfterJson = CatalogSnapshot(entity)
                        });
                        await _shopDb.SaveChangesAsync();
                        await transaction.CommitAsync();
                        TempData["Success"] = "Промените са записани.";
                        return entity switch
                        {
                            Partner partner => RedirectToAction(listAction, new { groupN = partner.GroupN, partnerN = partner.N }),
                            PartnerGroup group => RedirectToAction(listAction, new { groupN = group.N }),
                            _ => RedirectToAction(listAction)
                        };
                    }
                }
            }
            catch (DbUpdateConcurrencyException)
            {
                ModelState.AddModelError(string.Empty, "Записът е променен. Отворете го отново преди редакция.");
            }
            catch (DbUpdateException ex) when (ex.InnerException is SqlException sql && sql.Number is 2601 or 2627)
            {
                ModelState.AddModelError(string.Empty, "Вече съществува запис със същия код или идентифициращи данни. Проверете и неактивните записи.");
            }
            catch (DbUpdateException ex) when (ex.InnerException is SqlException { Number: 51039 or 547 })
            {
                ModelState.AddModelError(string.Empty, "Фирмената връзка е невалидна. Проверете титуляря и свързаните обекти.");
            }
            catch (SqlException ex) when (ex.Number is 51002 or 1205)
            {
                ModelState.AddModelError(string.Empty, "Картотеката е заета. Опитайте да запишете отново.");
            }
            await transaction.RollbackAsync();
            _shopDb.ChangeTracker.Clear();
        }
        await choices(form);
        if (form is PartnerForm { WasCompany: true, CanEditCompany: false }) return Forbid();
        await CatalogHistory(form, entityType);
        return View(editView, form);
    }

    // All catalog writers share this lock, including bulk moves and code allocation.
    private Task<int> LockPartnerCatalog() => _shopDb.Database.ExecuteSqlRawAsync("""
        DECLARE @result int;
        EXEC @result = sys.sp_getapplock @Resource=N'Algara.PartnerCatalog', @LockMode='Exclusive',
            @LockOwner='Transaction', @LockTimeout=15000;
        IF @result < 0 THROW 51002, 'Partner catalog is busy.', 1;
        """);

    private static readonly JsonSerializerOptions CatalogJson = new() { ReferenceHandler = ReferenceHandler.IgnoreCycles };
    private static string CatalogSnapshot<T>(T entity)
    {
        if (entity is not Partner partner || partner.TransferIban == null)
            return JsonSerializer.Serialize(entity, CatalogJson);
        var snapshot = JsonSerializer.SerializeToNode(partner, CatalogJson)!.AsObject();
        snapshot["AccountEnding"] = TransferAccount.Ending(partner.TransferIban);
        return snapshot.ToJsonString();
    }

    private async Task CatalogHistory(CatalogEditForm form, string type)
    {
        if (!form.N.HasValue) return;
        var id = form.N.Value.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var legacy = type == "Partner" && await CanAsync("Companies.View")
            ? await _shopDb.PartnerCatalogChanges.Where(c => c.EntityType == "CompanyMap" && c.AfterJson == id)
                .Select(c => (int?)c.EntityN).SingleOrDefaultAsync()
            : null;
        form.History = await _shopDb.PartnerCatalogChanges.AsNoTracking()
            .Where(c => (c.EntityType == type && c.EntityN == form.N) ||
                        (legacy.HasValue && c.EntityType == "Company" && c.EntityN == legacy))
            .OrderByDescending(c => c.N).Take(10).ToListAsync();
    }

    private async Task<bool> CanEditCompany() => await CanAsync("Companies.View") && await CanAsync("Companies.Edit");
    private async Task<bool> CanCreateCompany() => await CanAsync("Companies.View") && await CanAsync("Companies.Create");

    private async Task<List<SelectListItem>> CompanyChoices(int? exclude = null, int? selected = null, bool forEdit = false)
    {
        var choices = await _shopDb.Partners.AsNoTracking()
            .Where(c => c.N == c.CompanyPartnerN && c.N != exclude)
            .OrderBy(c => c.SiteName).ThenBy(c => c.N)
            .Select(c => new { c.N, c.SiteName, c.RegistrationNumber, c.IsActive }).ToListAsync();
        return choices.Select(c => new SelectListItem
        {
            Value = c.N.ToString(),
            Disabled = forEdit && !c.IsActive && c.N != selected,
            Text = c.SiteName + " · " + (c.RegistrationNumber ?? "без рег. номер") + (c.IsActive ? "" : " (неактивна)")
        }).ToList();
    }

    private async Task LoadPartnerRoles(PartnerForm form)
    {
        var role = await _shopDb.Partners.Where(p => p.N == form.N).Select(p => new
        {
            IsCompany = p.CompanyPartnerN == p.N,
            IsStore = _shopDb.Stores.Any(s => s.N == p.N),
            IsOwnCompany = _shopDb.OwnCompanyRegisters.Any(r => r.CompanyN == p.N)
        }).SingleOrDefaultAsync(HttpContext.RequestAborted);
        form.WasCompany = role?.IsCompany == true;
        form.IsStore = role?.IsStore == true;
        form.IsOwnCompany = role?.IsOwnCompany == true;
    }

    private async Task PartnerChoices(PartnerForm form)
    {
        if (form.N.HasValue)
        {
            await LoadPartnerRoles(form);
            if (form.WasCompany)
                form.SiteCount = await _shopDb.Partners.CountAsync(p => p.CompanyPartnerN == form.N && p.N != form.N);
        }
        if (form.CompanyPartnerN.HasValue)
            form.CompanyName = await _shopDb.Partners.Where(p => p.N == form.CompanyPartnerN && p.CompanyPartnerN == p.N)
                .Select(p => p.SiteName).SingleOrDefaultAsync();
        form.CanEditCompany = await CanEditCompany();
        form.CanCreateCompany = !form.IsStore && await CanCreateCompany() &&
            (!form.N.HasValue || !await RetailPartnerRegistry.Assigned(_shopDb).AnyAsync(p => p.N == form.N));
        form.Companies = await CompanyChoices(form.N, form.CompanyPartnerN, forEdit: true);
        form.Groups = PartnerGroupRow.BuildTree(await _shopDb.PartnerGroups.AsNoTracking().ToListAsync())
            .Select(g => new SelectListItem(g.Path, g.N.ToString())).ToList();
        await PartnerAccounts(form);
    }

    private async Task PartnerAccounts(PartnerForm form)
    {
        form.CanViewLinkedAccounts = form.N.HasValue && !form.IsStore && await CanAsync("Users.View") && await CanAsync("Users.ViewDossier");
        form.CanManageInvitations = form.CanViewLinkedAccounts && await CanAsync("Users.ManagePartnerLinks") &&
            await CanAsync("Users.ManageInvitations") && await CanAsync("Partners.View");
        if (form.CanViewLinkedAccounts)
        {
            var numbers = await _shopDb.ActivePartnerLinks().AsNoTracking().Where(l => l.PartnerN == form.N)
                .OrderBy(l => l.UserN).Skip((form.LinkedAccountsPage - 1) * 20).Take(21)
                .Select(l => l.UserN).ToListAsync(HttpContext.RequestAborted);
            form.HasMoreLinkedAccounts = numbers.Count > 20;
            var pageNumbers = numbers.Take(20).ToArray();
            form.LinkedAccounts = await _identityDb.Users.AsNoTracking().Where(u => pageNumbers.Contains(u.N))
                .OrderBy(u => u.N).Select(u => new PartnerLinkedAccountViewModel
                {
                    N = u.N, UserName = u.UserName, DisplayName = u.DisplayName, Email = u.Email, IsActive = u.IsActive
                }).ToListAsync(HttpContext.RequestAborted);
        }
    }

    private async Task GroupChoices(PartnerGroupForm form)
    {
        var groups = await _shopDb.PartnerGroups.AsNoTracking().ToListAsync();
        var excluded = form.N.HasValue ? PartnerCatalogRules.Descendants(groups, form.N.Value) : [];
        form.Parents = PartnerGroupRow.BuildTree(groups).Where(g => !excluded.Contains(g.N))
            .Select(g => new SelectListItem(g.Path, g.N.ToString())).ToList();
    }

    private static void AssignCompany(Partner partner, PartnerForm form)
    {
        partner.CompanyPartnerN = form.IsCompany ? partner.N : form.CompanyPartnerN;
        partner.CountryCode = form.IsCompany ? form.CountryCode!.ToUpperInvariant() : null;
        partner.RegistrationType = form.IsCompany ? form.RegistrationType : null;
        partner.RegistrationNumber = form.IsCompany ? PartnerCatalogRules.Identifier(form.RegistrationNumber) : null;
        partner.VatNumber = form.IsCompany ? PartnerCatalogRules.Identifier(form.VatNumber) : null;
    }
}
