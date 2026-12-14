using Algara.Identity.Authorization;
using Algara.Identity.Services;
using Algara.Identity.Data;
using Algara.Identity.Models;
using Algara.Web.Localization;
using Algara.Web.Services.Email;
using Algara.Web.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using System.Security.Claims;

namespace Algara.Web.Controllers;

[Route("Account")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class AccountEmailChangeController(IAccountEmailChangeService emailChange, StaffAccessService staffAccess,
    IdentityDbContext identity, TimeProvider clock) : Controller
{
    public override void OnActionExecuting(ActionExecutingContext context)
    {
        Response.Headers["Referrer-Policy"] = "no-referrer";
        base.OnActionExecuting(context);
    }

    [Authorize, HttpGet("ChangeEmail")]
    public async Task<IActionResult> ChangeEmail()
    {
        if (ExternalLoginSession.IsExternal(User) || await staffAccess.IsStaffAsync(User, HttpContext.RequestAborted)) return Forbid();
        var id = User.FindFirstValue(ClaimTypes.NameIdentifier);
        var now = clock.GetUtcNow().UtcDateTime;
        ViewData["EmailChangeWait"] = await identity.AccountEmailTokens.AsNoTracking()
            .AnyAsync(t => t.Purpose == AccountEmailPurpose.EmailChangeUndo && t.ExpiresAtUtc > now &&
                t.ConsumedAtUtc == null && t.RevokedAtUtc == null &&
                identity.Users.Any(u => u.Id == id && u.N == t.UserN), HttpContext.RequestAborted);
        return View(new ChangeLoginEmailForm());
    }

    [Authorize, HttpPost("ChangeEmail"), ValidateAntiForgeryToken, EnableRateLimiting("AccountEmailChangeRequest")]
    public async Task<IActionResult> ChangeEmail([FromForm] ChangeLoginEmailForm form)
    {
        var ct = HttpContext.RequestAborted;
        if (ExternalLoginSession.IsExternal(User) || await staffAccess.IsStaffAsync(User, ct)) return Forbid();

        if (ModelState.IsValid)
        {
            var result = await emailChange.RequestEmailChangeAsync(User, form.Email, form.CurrentPassword, ct);
            if (result.Success)
                return RedirectToAction(nameof(AccountController.Profile), "Account", new { tab = "details" });
            ModelState.AddModelError(string.Empty, result.Error ?? AccessResources.Get("EmailChangeFailed"));
        }

        form.CurrentPassword = string.Empty;
        ClearPasswordValue(nameof(form.CurrentPassword));
        return View(form);
    }

    [AllowAnonymous, HttpGet("ConfirmEmailChange")]
    public IActionResult ConfirmEmailChange() => View(new AccountEmailTokenForm());

    [AllowAnonymous, HttpPost("ConfirmEmailChange"), ValidateAntiForgeryToken, EnableRateLimiting("AccountEmail")]
    public async Task<IActionResult> ConfirmEmailChange([FromForm] AccountEmailTokenForm form)
    {
        if (ModelState.IsValid)
        {
            var result = await emailChange.ConfirmEmailChangeAsync(form.Token, HttpContext.RequestAborted);
            if (result.Success)
            {
                await RefreshViewerAsync();
                return RememberResult("confirmed");
            }
            if (result.Error == AccountEmailRules.InvalidLink) return RememberResult("confirmation-expired");
            ModelState.AddModelError(string.Empty, result.Error ?? AccessResources.Get("EmailChangeFailed"));
        }
        if (ModelState[nameof(form.Token)]?.Errors.Count > 0) return RememberResult("confirmation-expired");
        return View(form);
    }

    [AllowAnonymous, HttpGet("UndoEmailChange")]
    public IActionResult UndoEmailChange() => View(new ResetPasswordForm());

    [AllowAnonymous, HttpPost("UndoEmailChange"), ValidateAntiForgeryToken, EnableRateLimiting("AccountEmail")]
    public async Task<IActionResult> UndoEmailChange([FromForm] ResetPasswordForm form)
    {
        if (ModelState.IsValid)
        {
            var result = await emailChange.UndoEmailChangeAsync(form.Token, form.Password, HttpContext.RequestAborted);
            if (result.Success)
            {
                await RefreshViewerAsync();
                return RememberResult("restored");
            }
            if (result.Error == AccountEmailRules.InvalidLink) return RememberResult("recovery-expired");
            ModelState.AddModelError(string.Empty, result.Error ?? AccessResources.Get("EmailChangeFailed"));
        }

        form.Password = form.ConfirmPassword = string.Empty;
        ClearPasswordValue(nameof(form.Password));
        ClearPasswordValue(nameof(form.ConfirmPassword));
        if (ModelState[nameof(form.Token)]?.Errors.Count > 0) return RememberResult("recovery-expired");
        return View(form);
    }

    // Language changes may re-render a recent outcome, never the submitted link or passwords.
    // The URL alone cannot assert success. The protected TempData cookie must agree.
    [AllowAnonymous, HttpGet("EmailChangeResult/{outcome}")]
    public IActionResult EmailChangeResult([FromRoute] string outcome)
    {
        if (TempData.Peek("EmailChangeOutcome") as string != outcome ||
            TempData.Peek("EmailChangeUntil") is not DateTime until || until <= clock.GetUtcNow().UtcDateTime)
            return NotFound();
        return RenderResult(outcome);
    }

    private IActionResult RememberResult(string outcome)
    {
        TempData["EmailChangeOutcome"] = outcome;
        TempData["EmailChangeUntil"] = clock.GetUtcNow().AddMinutes(10).UtcDateTime;
        return RenderResult(outcome);
    }

    private IActionResult RenderResult(string outcome)
    {
        ViewData["EmailChangeOutcome"] = outcome;
        return outcome switch
        {
            "confirmed" => View("EmailChangeConfirmed"),
            "restored" => View("~/Views/AccountEmail/Completed.cshtml"),
            "confirmation-expired" or "recovery-expired" => View("LinkExpired"),
            _ => NotFound()
        };
    }

    // A successful POST may have just revoked the browser that opened the link.
    // Render this response as a guest in that case, without issuing any session.
    private async Task RefreshViewerAsync()
    {
        if (User.Identity?.IsAuthenticated == true &&
            await StaffAccessService.FindAuthenticatedUserAsync(identity, User, HttpContext.RequestAborted) == null)
            HttpContext.User = new ClaimsPrincipal(new ClaimsIdentity());
    }

    private void ClearPasswordValue(string field)
    {
        if (ModelState.TryGetValue(field, out var entry)) entry.RawValue = entry.AttemptedValue = null;
    }
}
