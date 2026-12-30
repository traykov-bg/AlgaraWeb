using Algara.Identity.Authorization;
using Algara.Identity.Data;
using Algara.Web.Authorization;
using Algara.Web.Services.Withdrawals;
using Algara.Web.ViewModels.Admin;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Algara.Web.Controllers;

[Authorize(Policy = RequirePermissionAttribute.StaffPolicy)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[Route("admin/withdrawals")]
public sealed class AdminWithdrawalsController(IdentityDbContext db, WithdrawalService withdrawals) : Controller
{
    [HttpGet(""), RequirePermission(PermissionCatalog.Orders.View)]
    public async Task<IActionResult> Index(bool all = false, int page = 1, int pageSize = ReportPager.DefaultSize)
    {
        var ct = HttpContext.RequestAborted;
        var requests = db.ContractWithdrawals.AsNoTracking();
        var active = requests.Where(AdminWithdrawalList.NeedsAttention);
        var activeCount = await active.CountAsync(ct);
        var totalCount = await requests.CountAsync(ct);
        var count = all ? totalCount : activeCount;
        pageSize = ReportPager.Normalize(pageSize);
        var pages = ReportPager.PageCount(count, pageSize);
        page = Math.Clamp(page, 1, pages);
        var filters = new Dictionary<string, string>();
        if (all) filters["all"] = "true";
        var pager = new ReportPager(nameof(Index), page, pages, count, pageSize, filters);

        // Only project the outbox state. Its protected payload is never needed on this screen.
        var rows = await (all ? requests : active)
            .OrderByDescending(w => w.SubmittedAtUtc).ThenByDescending(w => w.Id)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .Select(w => new AdminWithdrawalRow(w, w.EmailMessage.State)).ToListAsync(ct);
        return View(new AdminWithdrawalList(rows, all, activeCount, totalCount, pager));
    }

    [HttpPost("review"), ValidateAntiForgeryToken]
    [RequirePermission(PermissionCatalog.Orders.View, PermissionCatalog.Orders.ChangeStatus)]
    public async Task<IActionResult> Review([FromForm] Guid id, [FromForm] string version,
        bool all = false, int page = 1, int pageSize = ReportPager.DefaultSize)
    {
        if (!ModelState.IsValid || id == Guid.Empty || version?.Length != 12) return BadRequest();
        var saved = await withdrawals.ReviewByStaffAsync(id, version, User, HttpContext.RequestAborted);
        return ResultPage(saved, "Заявлението е отбелязано като прегледано.", all, page, pageSize);
    }

    [HttpPost("retry"), ValidateAntiForgeryToken]
    [RequirePermission(PermissionCatalog.Orders.View, PermissionCatalog.Orders.ChangeStatus)]
    public async Task<IActionResult> Retry([FromForm] Guid id, [FromForm] string version,
        bool all = false, int page = 1, int pageSize = ReportPager.DefaultSize)
    {
        if (!ModelState.IsValid || id == Guid.Empty || version?.Length != 12) return BadRequest();
        var saved = await withdrawals.RetryEmailAsync(id, version, User, HttpContext.RequestAborted);
        return ResultPage(saved, "Потвърждението е добавено за повторно изпращане.", all, page, pageSize);
    }

    private IActionResult ResultPage(bool saved, string success, bool all, int page, int pageSize)
    {
        if (saved) TempData["Success"] = success;
        else TempData["Error"] = "Действието не е изпълнено. Проверете актуалното състояние на заявлението и правата си.";
        return RedirectToAction(nameof(Index), new { all, page, pageSize });
    }
}
