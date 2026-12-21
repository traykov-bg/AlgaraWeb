using System.Data;
using System.Security.Claims;
using Algara.Data.Data;
using Algara.Data.Models;
using Algara.Identity.Authorization;
using Algara.Identity.Data;
using Algara.Web.Authorization;
using Algara.Web.Services.Warehouse;
using Algara.Web.ViewModels.Admin;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Algara.Web.Controllers;

[Authorize(Policy = "Staff")]
[RequirePermission(PermissionCatalog.Settings.Manage, PermissionCatalog.Partners.View, PermissionCatalog.Orders.View)]
[ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
[Route("admin/warehouse/reconcile")]
public sealed class AdminWarehouseReconciliationController(ShopDbContext db, TimeProvider clock) : Controller
{
    [HttpGet("")]
    public async Task<IActionResult> Index(string? q, string? state, int? orderN, int? productN, int? variantN,
        int page = 1, int size = 20)
    {
        if (!ModelState.IsValid || orderN <= 0 || productN <= 0 || variantN <= 0 || q?.Length > 150) return BadRequest();
        var ct = HttpContext.RequestAborted;
        var company = await db.OwnCompanyRegisters.AsNoTracking().Include(r => r.Company)
            .SingleAsync(r => r.N == OwnCompanyRegister.SingletonN, ct);
        var model = new WarehouseReconciliation
        {
            Q = q?.Trim(), State = state, OrderN = orderN, ProductN = productN, VariantN = variantN,
            Size = size is 10 or 50 ? size : 20, Page = Math.Max(1, page)
        };
        if (company.Company is not { IsActive: true, IsCompany: true }) return View(model);
        model.CompanyN = company.CompanyN;
        model.CompanyName = company.Company.SiteName;
        model.CompanyVersion = Convert.ToBase64String(company.RowVersion);
        model.Active = await WarehouseCutover.ActiveCompanyAsync(db, ct) == model.CompanyN;
        var now = clock.GetUtcNow().UtcDateTime;
        if (!model.Active && !model.ShowLines)
            model.Review = await WarehouseCutover.ReviewAsync(db, company.Company.N, now, ct);
        var query = new WarehouseReconciliationQuery(db, now);
        if (model.ShowLines) await query.LoadLinesAsync(model, ct);
        else await query.LoadPositionsAsync(model, ct);
        return View(model);
    }

    [HttpPost("reserve"), ValidateAntiForgeryToken]
    public Task<IActionResult> Reserve(WarehouseReservationForm form) => SaveAsync(form, false);

    [HttpPost("release"), ValidateAntiForgeryToken]
    public Task<IActionResult> Release(WarehouseReservationForm form) => SaveAsync(form, true);

    [HttpPost("activate"), ValidateAntiForgeryToken]
    public Task<IActionResult> Activate(WarehouseActivationForm form) => SaveAsync(form, false);

    private async Task<IActionResult> SaveAsync(WarehouseReconciliationForm request, bool release)
    {
        var ct = HttpContext.RequestAborted;
        int? orderN = null;
        const string stale = "Фирмата, поръчката или складовата наличност е променена. Проверете данните отново.";
        IActionResult Back(string? error)
        {
            TempData[error == null ? "WarehouseReservationSaved" : "WarehouseReservationError"] =
                error ?? (request is WarehouseActivationForm ? "Включени са складовите наличности и изписването с разписка." :
                    release ? "Резервацията е освободена." : "Бройките са запазени за поръчката.");
            return RedirectToAction(nameof(Index), new { orderN });
        }
        if (!ModelState.IsValid || request.CompanyN <= 0) return Back(stale);
        if (request is WarehouseActivationForm { Valid: false })
            return Back("Потвърдете проверките и опишете резултата от сверяването.");
        if (request is WarehouseReservationForm line && (line.StoreStockN <= 0 || line.OrderItemN <= 0 || line.Quantity <= 0))
            return Back("Изберете склад и положителен брой за реда на поръчката.");

        try
        {
            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            await db.Database.ExecuteSqlRawAsync("""
                DECLARE @r int;
                EXEC @r=sys.sp_getapplock @Resource=N'Algara.AccessManagement',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=15000;
                IF @r<0 THROW 51004,'Settings busy.',1;
                EXEC @r=sys.sp_getapplock @Resource=N'Algara.Warehouse',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=15000;
                IF @r<0 THROW 51004,'Warehouse busy.',1;
                """, ct);
            await using var identity = new IdentityDbContext(new DbContextOptionsBuilder<IdentityDbContext>()
                .UseSqlServer(db.Database.GetDbConnection()).Options);
            await identity.Database.UseTransactionAsync(tx.GetDbTransaction(), ct);
            var access = new StaffAccessService(identity);
            if (!await access.HasPermissionAsync(User, PermissionCatalog.Settings.Manage, ct) ||
                !await access.HasPermissionAsync(User, PermissionCatalog.Partners.View, ct) ||
                !await access.HasPermissionAsync(User, PermissionCatalog.Orders.View, ct)) return Forbid();
            db.ChangeTracker.Clear();
            var register = await db.OwnCompanyRegisters.AsNoTracking().Include(r => r.Company)
                .SingleAsync(r => r.N == OwnCompanyRegister.SingletonN, ct);
            if (register.CompanyN != request.CompanyN || Convert.ToBase64String(register.RowVersion) != request.CompanyVersion ||
                register.Company is not { IsActive: true, IsCompany: true })
                return Back(stale);
            var actorId = User.FindFirstValue(ClaimTypes.NameIdentifier)!;
            var now = clock.GetUtcNow().UtcDateTime;
            if (request is WarehouseActivationForm activation)
            {
                if (await WarehouseCutover.ActiveCompanyAsync(db, ct) != null) return Back(stale);
                var review = await WarehouseCutover.ReviewAsync(db, request.CompanyN, now, ct);
                if (!review.CanActivate || review.Version != activation.ReviewVersion)
                    return Back("Данните за сверяване са променени. Проверете ги отново преди включване.");
                await WarehouseCutover.ActivateAsync(db, request.CompanyN, review, activation.Note!.Trim(), actorId, now, ct);
                await db.SaveChangesAsync(ct);
                await tx.CommitAsync(ct);
                return Back(null);
            }
            var form = (WarehouseReservationForm)request;
            var stock = await db.StoreStocks.SingleOrDefaultAsync(s => s.N == form.StoreStockN &&
                s.Store.Partner.IsActive && s.Store.Partner.CompanyPartnerN == form.CompanyN &&
                s.Store.Partner.Company!.IsActive && s.Store.Partner.Company.CompanyPartnerN == form.CompanyN, ct);
            if (stock == null) return Back(stale);
            var item = await db.OrderItems.Include(i => i.Order).SingleOrDefaultAsync(i => i.N == form.OrderItemN, ct);
            if (item == null || !WarehouseReservations.Matches(stock, item)) return Back(stale);
            orderN = item.OrderN;
            if (Convert.ToBase64String(item.Order.RowVersion) != form.OrderVersion ||
                Convert.ToBase64String(stock.RowVersion) != form.StockVersion) return Back(stale);
            if (!release && await WarehouseCutover.ActiveCompanyAsync(db, ct) == form.CompanyN &&
                await WarehouseAvailability.Included(db, form.CompanyN).AnyAsync(s => s.N == stock.N, ct))
            {
                var free = await WarehouseAvailability.FreeAsync(db, form.CompanyN, [stock.ProductN], now, ct);
                if (free.GetValueOrDefault((stock.ProductN, stock.VariantN)) < form.Quantity)
                    return Back("Недостатъчни свободни бройки след резервите за чакащите поръчки.");
            }
            var error = release
                ? await WarehouseReservations.ReleaseAsync(db, stock, item.N, form.Quantity, actorId, now, ct)
                : await WarehouseReservations.ReserveAsync(db, stock, item.N, form.Quantity, actorId, now, ct);
            if (error != null) return Back(error);
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return Back(null);
        }
        catch (DbUpdateException) { db.ChangeTracker.Clear(); return Back(stale); }
        catch (SqlException ex) when (ex.Number is 1205 or 1222 or 51004)
        { db.ChangeTracker.Clear(); return Back("Складът се обработва в момента. Опитайте отново."); }
    }
}
