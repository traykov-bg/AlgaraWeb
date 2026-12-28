using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using Algara.Data.Data;
using Algara.Identity.Authorization;
using Algara.Web.Authorization;
using Algara.Web.Services.CatalogTransfer;
using Algara.Web.Services.Warehouse;
using Algara.Web.ViewModels.Admin;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace Algara.Web.Controllers;

[Authorize(Policy = "Staff")]
[RequirePermission(PermissionCatalog.Warehouse.View, PermissionCatalog.Warehouse.Inventory)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[Route("admin/warehouse/inventory")]
public sealed class AdminInventoryExcelController(ShopDbContext db, InventoryExcelService inventory,
    WarehousePostingService posting, WarehouseQueries queries, StaffAccessService access, IDataProtectionProvider protection) : Controller
{
    private const string Expired = "Проектът е изтекъл или е недостъпен. Започнете ново преброяване.";
    private const string Changed = "Складът или артикулите са променени. Проверете отново преброените бройки спрямо обновените данни.";
    private const string Unavailable = "Изберете склад на текущата фирма.";
    private const int UploadLimit = 8 * 1024 * 1024;
    private static readonly MemoryCache Drafts = new(new MemoryCacheOptions { SizeLimit = 64 * 1024 * 1024 });
    private readonly IDataProtector legacyTickets = protection.CreateProtector("Algara.InventoryExcel.Template.v1");
    private string Actor => User.FindFirstValue(ClaimTypes.NameIdentifier)!;

    // The version belongs to the server draft. New counting sheets contain only article data.
    private sealed record Template(int CompanyN, int StoreN, string Version);
    private sealed record Draft(string Actor, Guid SubmissionId, Template Source, string? FileName,
        IReadOnlyList<InventoryExcelEntry> Rows, IReadOnlyDictionary<int, string> Costs, string? ReturnUrl = null, InventoryExcelReview? Reviewed = null);

    private Task<bool> Can(string permission, CancellationToken ct) => access.HasPermissionAsync(User, permission, ct);

    private async Task<InventoryExcelPage> PageAsync(int storeN, CancellationToken ct)
    {
        var company = await db.OwnCompanyRegisters.Where(r => r.Company != null && r.Company.IsActive &&
            r.Company.CompanyPartnerN == r.CompanyN).Select(r => r.CompanyN).SingleOrDefaultAsync(ct);
        var active = company > 0 && await WarehouseCutover.ActiveCompanyAsync(db, ct) == company;
        var stores = company > 0 ? await db.Stores.Where(w => w.Partner.IsActive &&
                w.Partner.CompanyPartnerN == company && w.N != company)
            .OrderBy(w => w.Partner.SiteName).ThenBy(w => w.N)
            .Select(w => new WarehouseOption(w.N, w.Partner.SiteName)).ToListAsync(ct) : [];
        return new()
        {
            Stores = stores,
            StoreN = stores.Any(w => w.N == storeN) ? storeN : storeN == 0 && stores.Count == 1 ? stores[0].N : 0,
            CanExport = active && await Can(PermissionCatalog.Products.Export, ct),
            CanImport = active && await Can(PermissionCatalog.Products.Import, ct),
            CanPrice = await Can(PermissionCatalog.Prices.Cost, ct)
        };
    }

    private async Task<IActionResult> StartAsync(int storeN, CancellationToken ct, string? error = null,
        bool excel = false, int? productN = null, int? variantN = null, string? returnUrl = null)
    {
        var page = await PageAsync(storeN, ct);
        page.ReturnUrl = Url.IsLocalUrl(returnUrl) ? returnUrl : null;
        page.ProductN = productN;
        page.VariantN = variantN;
        page.ExcelOpen = excel;
        page.Error = error ?? (storeN != 0 && page.StoreN != storeN ? Unavailable : null);
        if (page.StoreN == 0) return View("Index", page);
        var snapshot = await inventory.SnapshotAsync(page.StoreN, ct, withImages: true, allowManual: true);
        if (snapshot == null)
        {
            page.Error = Unavailable;
            return View("Index", page);
        }
        var rows = new List<InventoryExcelEntry>();
        if (productN.HasValue)
        {
            var item = snapshot.Rows.FirstOrDefault(x => x.ProductN == productN && x.VariantN == variantN);
            if (item != null) rows.Add(new(InventoryDraftRows.FirstManual, item.Code, item.Sku, ""));
            else page.Error = "Артикулът липсва в избрания склад или каталога.";
        }
        var draft = new Draft(Actor, Guid.NewGuid(), new(snapshot.CompanyN, snapshot.StoreN, snapshot.Version),
            null, rows, new Dictionary<int, string>(), page.ReturnUrl);
        return await ShowAsync(draft, snapshot, false, ct, page.Error, initial: page);
    }

    [HttpGet("")]
    public Task<IActionResult> Index(int storeN, CancellationToken ct, bool excel = false,
        int? productN = null, int? variantN = null, string? returnUrl = null) =>
        StartAsync(storeN, ct, null, excel, productN, variantN, returnUrl);

    [HttpGet("/admin/warehouse/inventory-excel")]
    public IActionResult Legacy(int storeN) => RedirectToAction(nameof(Index), new { storeN, excel = true });

    [HttpGet("catalog")]
    public async Task<IActionResult> Catalog(int storeN, string? q, CancellationToken ct)
    {
        if (storeN <= 0 || (await PageAsync(storeN, ct)).StoreN != storeN) return BadRequest();
        var products = await queries.ProductsAsync(q, false, ct);
        return Json(products.Select(p =>
        {
            var stock = p.Stores.FirstOrDefault(s => s.StoreN == storeN);
            return new
            {
                p.ProductN, p.VariantN, p.Sku,
                Name = string.IsNullOrEmpty(p.Variant) ? p.Name : p.Name + " · " + p.Variant,
                Quantity = stock?.Quantity ?? 0, Reserved = stock?.Reserved ?? 0
            };
        }));
    }

    [HttpGet("template"), RequirePermission(PermissionCatalog.Products.Export)]
    public async Task<IActionResult> TemplateFile(int storeN, CancellationToken ct, int part = 1)
    {
        if (!ModelState.IsValid || part < 1) return BadRequest();
        var data = await inventory.SnapshotAsync(storeN, ct);
        if (data == null) return await StartAsync(0, ct, Unavailable);
        if ((part - 1L) * InventoryExcelPage.PartSize >= data.Rows.Count)
            return await StartAsync(storeN, ct, "Изберете част от актуалния списък с артикули.");
        var rows = data.Rows.Skip((part - 1) * InventoryExcelPage.PartSize).Take(InventoryExcelPage.PartSize)
            .Select(p => new InventoryExcelRow(p.Code, p.Sku, p.Name)).ToArray();
        try
        {
            return File(InventoryWorkbook.Write(rows),
                "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                $"Algara-inventory-{part}.xlsx");
        }
        catch (InvalidDataException ex) { return await StartAsync(storeN, ct, ex.Message); }
    }

    [HttpPost("upload"), ValidateAntiForgeryToken, RequirePermission(PermissionCatalog.Products.Import)]
    [RequestSizeLimit(UploadLimit + EditLimit)]
    [RequestFormLimits(MultipartBodyLengthLimit = UploadLimit + EditLimit, ValueCountLimit = FieldLimit)]
    public async Task<IActionResult> Upload(int storeN, IFormFile? file, [FromForm] Guid? draftId, CancellationToken ct)
    {
        Draft? previous = null;
        if (draftId.HasValue)
        {
            if (Get(draftId.Value) is not { Reviewed: null } current || current.Source.StoreN != storeN)
                return await StartAsync(storeN, ct, Expired, true);
            previous = await EditedAsync(current, ct);
            if (previous == null) return BadRequest(InvalidEdits);
        }
        var snapshot = await inventory.SnapshotAsync(storeN, ct, withImages: true);
        if (snapshot == null || previous != null && previous.Source.CompanyN != snapshot.CompanyN)
            return await StartAsync(0, ct, Unavailable);
        Task<IActionResult> Failed(string message) => previous == null ? StartAsync(storeN, ct, message, true)
            : ShowAsync(previous, snapshot, false, ct, message, excel: true);

        if (!ModelState.IsValid || file == null || file.Length is <= 0 or > UploadLimit ||
            !string.Equals(Path.GetExtension(file.FileName), ".xlsx", StringComparison.OrdinalIgnoreCase))
            return await Failed("Изберете Excel файл .xlsx до 8 MB.");

        InventoryExcelFile parsed;
        try
        {
            using var buffer = new MemoryStream((int)file.Length);
            await file.CopyToAsync(buffer, ct);
            buffer.Position = 0;
            parsed = InventoryWorkbook.Read(buffer);
            // Legacy exports named a specific warehouse. Preserve that boundary, but
            // compare all counts to today's balances, regardless of the export version.
            if (parsed.Ticket is { } ticket)
            {
                var legacy = JsonSerializer.Deserialize<Template>(legacyTickets.Unprotect(ticket));
                if (legacy == null || storeN != legacy.StoreN || legacy.CompanyN != snapshot.CompanyN)
                    return await Failed("Файлът е за друг склад. Изберете правилния склад или изтеглете нов шаблон.");
            }
        }
        catch (InvalidDataException ex) { return await Failed(ex.Message); }
        catch (Exception ex) when (ex is CryptographicException or JsonException or FormatException)
        {
            return await Failed("Неуспешна проверка на шаблона. Изтеглете нов файл от този екран.");
        }
        var name = Path.GetFileName(file.FileName);
        if (name.Length > 255) name = name[^255..];
        var merged = InventoryDraftRows.Merge(previous?.Rows ?? [], previous?.Costs, parsed.Rows);
        var source = previous is { Rows.Count: > 0 } ? previous.Source :
            new Template(snapshot.CompanyN, snapshot.StoreN, snapshot.Version);
        var draft = new Draft(Actor, previous?.SubmissionId ?? Guid.NewGuid(), source,
            name, merged.Rows, merged.Costs, previous?.ReturnUrl);
        return await ShowAsync(draft, snapshot, false, ct);
    }

    private Draft? Get(Guid id) =>
        Drafts.TryGetValue<Draft>(id, out var draft) && draft?.Actor == Actor ? draft : null;

    // Never update a draft in place. Two browser tabs must not be able to confirm each other's edits.
    private static bool Cache(Guid id, Draft value)
    {
        var bytes = 4096L + value.Rows.Sum(r => 1408L + 2L * (r.Sku.Length + r.Code.Length + r.Count.Length))
            + (value.Reviewed?.Lines.Sum(l => 2L * (l.Name.Length + (l.ImageUrl?.Length ?? 0) + (l.Error?.Length ?? 0))) ?? 0);
        if (bytes > 16 * 1024 * 1024) return false;
        Drafts.Set(id, value, new MemoryCacheEntryOptions
        {
            AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(20), Size = bytes
        });
        return Drafts.TryGetValue(id, out _);
    }

    private async Task<IActionResult> ShowAsync(Draft draft, InventoryExcelSnapshot snapshot, bool review,
        CancellationToken ct, string? error = null, string? reason = null,
        InventoryExcelPage? initial = null, bool excel = false, string? info = null)
    {
        var page = initial ?? await PageAsync(snapshot.StoreN, ct);
        page.ReturnUrl = draft.ReturnUrl;
        page.PositionCount = snapshot.Rows.Count;
        page.ExcelOpen |= excel;
        page.Info = info;
        if (page.StoreN != draft.Source.StoreN || snapshot.CompanyN != draft.Source.CompanyN)
            return View("Index", new InventoryExcelPage { Stores = page.Stores, Error = Unavailable });
        if (!page.CanPrice && draft.Costs.Count > 0 || draft.FileName != null && !page.CanImport) return Forbid();
        var result = InventoryExcelService.Review(snapshot, draft.Rows, draft.Costs, page.CanPrice, fromExcel: draft.FileName != null);
        var changed = draft.Source.Version != snapshot.Version;
        if (changed)
        {
            error = Changed;
            draft = draft with { Source = draft.Source with { Version = snapshot.Version } };
        }
        var matched = !result.CanPost && result.Lines.Any(l => l.Counted.HasValue) &&
            result.Lines.All(l => l.Error == null && (l.Difference ?? 0) == 0);
        if (review && !changed && matched)
        {
            TempData["Success"] = WarehousePostingService.InventoryMatches;
            return RedirectToAction(nameof(Index), new { storeN = snapshot.StoreN, draft.ReturnUrl });
        }
        page.Confirming = review && !changed && result.CanPost;
        page.DraftId = Guid.NewGuid();
        if (!Cache(page.DraftId, draft with { Reviewed = page.Confirming ? result : null }))
        {
            page.Error = "Недостатъчно място за преглед. Опитайте отново с по-малък списък.";
            return View("Index", page);
        }
        page.FileName = draft.FileName;
        page.Review = result;
        page.Error = error;
        page.Reason = reason;
        return View("Index", page);
    }

    private const int FieldLimit = 60000;
    private const int EditLimit = 8 * 1024 * 1024;
    private const string InvalidEdits = "Липсващи или невалидни полета за преброяване.";

    private async Task<Draft?> EditedAsync(Draft draft, CancellationToken ct)
    {
        var edited = ReadEdits(draft.Rows, await Request.ReadFormAsync(ct));
        return !ModelState.IsValid || edited == null ? null :
            draft with { Rows = edited.Value.Rows, Costs = edited.Value.Costs };
    }

    private Task<InventoryExcelSnapshot?> CurrentAsync(Draft draft, CancellationToken ct) =>
        inventory.SnapshotAsync(draft.Source.StoreN, ct, withImages: true, allowManual: draft.FileName == null);

    [HttpPost("add"), ValidateAntiForgeryToken]
    [RequestFormLimits(ValueCountLimit = FieldLimit, ValueLengthLimit = 65536), RequestSizeLimit(EditLimit)]
    public async Task<IActionResult> Add([FromForm] Guid draftId, [FromForm] string selection, CancellationToken ct)
    {
        if (Get(draftId) is not { Reviewed: null } draft) return await StartAsync(0, ct, Expired);
        if (draft.FileName != null && !await Can(PermissionCatalog.Products.Import, ct)) return Forbid();
        var edited = await EditedAsync(draft, ct);
        if (edited == null || string.IsNullOrEmpty(selection)) return BadRequest(InvalidEdits);
        var snapshot = await CurrentAsync(edited, ct);
        if (snapshot == null || snapshot.CompanyN != edited.Source.CompanyN) return await StartAsync(0, ct, Unavailable);
        var rows = InventoryDraftRows.Select(snapshot, edited.Rows, selection, out var message);
        if (rows == null) return await ShowAsync(edited, snapshot, false, ct, message);
        var ids = rows.Select(r => r.Row).ToHashSet();
        var prices = edited.Costs.Where(kv => ids.Contains(kv.Key)).ToDictionary();
        return await ShowAsync(edited with { Rows = rows, Costs = prices }, snapshot, false, ct, info: message);
    }

    [HttpPost("review"), ValidateAntiForgeryToken]
    [RequestFormLimits(ValueCountLimit = FieldLimit, ValueLengthLimit = 65536), RequestSizeLimit(EditLimit)]
    public async Task<IActionResult> Review([FromForm] Guid draftId, CancellationToken ct)
    {
        if (Get(draftId) is not { Reviewed: null } draft) return await StartAsync(0, ct, Expired);
        if (draft.FileName != null && !await Can(PermissionCatalog.Products.Import, ct)) return Forbid();
        var edited = await EditedAsync(draft, ct);
        if (edited == null) return BadRequest(InvalidEdits);
        var snapshot = await CurrentAsync(edited, ct);
        if (snapshot == null || snapshot.CompanyN != edited.Source.CompanyN) return await StartAsync(0, ct, Unavailable);
        if (edited.Rows.Count == 0) return await ShowAsync(draft, snapshot, false, ct, "Оставете поне един ред за проверка.");
        if (edited.Rows.All(r => r.Count.Length == 0))
            return await ShowAsync(edited, snapshot, false, ct, "Въведете поне едно преброено количество.");
        return await ShowAsync(edited, snapshot, true, ct);
    }

    // Only counts, explicit exclusions and new costs are editable. A missing input is not a blank count.
    internal static (List<InventoryExcelEntry> Rows, Dictionary<int, string> Costs)? ReadEdits(
        IReadOnlyList<InventoryExcelEntry> source, IFormCollection form)
    {
        List<InventoryExcelEntry> rows = [];
        Dictionary<int, string> costs = [];
        foreach (var entry in source)
        {
            var exclude = form[$"exclude-{entry.Row}"];
            if (exclude.Count == 1 && exclude[0] == "true") continue;
            var count = form[$"count-{entry.Row}"];
            var price = form[$"cost-{entry.Row}"];
            if (exclude.Count != 0 || count.Count != 1 || price.Count > 1 ||
                count[0]?.Length > 128 || price.FirstOrDefault()?.Length > 64) return null;
            rows.Add(entry with { Count = count[0]?.Trim() ?? "" });
            if (price.FirstOrDefault()?.Trim() is { Length: > 0 } cost) costs.Add(entry.Row, cost);
        }
        return (rows, costs);
    }

    [HttpPost("edit"), ValidateAntiForgeryToken]
    public async Task<IActionResult> Edit([FromForm] Guid draftId, CancellationToken ct)
    {
        if (Get(draftId) is not { Reviewed: not null } draft) return await StartAsync(0, ct, Expired);
        var snapshot = await CurrentAsync(draft, ct);
        return snapshot == null ? await StartAsync(0, ct, Unavailable) : await ShowAsync(draft, snapshot, false, ct);
    }

    [HttpPost("confirm"), ValidateAntiForgeryToken]
    public async Task<IActionResult> Confirm([FromForm] Guid draftId, [FromForm] string? reason,
        [FromForm] bool agreement, [FromForm] int? confirmedStoreN, CancellationToken ct)
    {
        if (Get(draftId) is not { Reviewed: { CanPost: true } review } draft)
            return await StartAsync(0, ct, Expired);
        if (draft.FileName != null && !await Can(PermissionCatalog.Products.Import, ct)) return Forbid();
        if (draft.Costs.Count > 0 && !await Can(PermissionCatalog.Prices.Cost, ct)) return Forbid();
        var error = draft.FileName != null && (confirmedStoreN != draft.Source.StoreN ||
            Request.Form["confirmedStoreN"].Count != 1) ? "Потвърдете склада за преброяването от Excel." :
            !ModelState.IsValid || !agreement ? "Потвърдете, че сте проверили разликите." :
            string.IsNullOrWhiteSpace(reason) || reason.Length > 2000 ? "Въведете основание до 2000 знака." : null;
        if (error == null)
        {
            var input = new WarehouseInput
            {
                Operation = "inventory", StoreN = draft.Source.StoreN, CompanyN = draft.Source.CompanyN,
                Note = reason!.Trim(), SubmissionId = draft.SubmissionId, Lines = review.Inputs
            };
            var saved = await posting.PostInventoryExcelAsync(input, draft.Source.Version, User, ct, fromExcel: draft.FileName != null);
            if (saved.Error == null)
            {
                TempData["WarehouseSaved"] = "Разликите от инвентаризацията са записани.";
                return RedirectToAction(nameof(AdminWarehouseController.Document), "AdminWarehouse",
                    new { n = saved.DocumentN, tab = "stock", storeN = input.StoreN });
            }
            error = saved.Error;
        }
        var snapshot = await CurrentAsync(draft, ct);
        return snapshot == null ? await StartAsync(0, ct, Unavailable)
            : await ShowAsync(draft, snapshot, true, ct, error, reason);
    }
}
