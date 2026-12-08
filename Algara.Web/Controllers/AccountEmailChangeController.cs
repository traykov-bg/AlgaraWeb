using Algara.Identity.Authorization;
using Algara.Identity.Services;
using Algara.Web.Services.Email;
using Algara.Web.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.RateLimiting;

namespace Algara.Web.Controllers;

[Route("Account")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class AccountEmailChangeController(IAccountEmailChangeService emailChange, StaffAccessService staffAccess) : Controller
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
            {
                TempData["ProfileStatus"] = "Заявката за смяна на имейла е записана. Ще получите връзка за потвърждение на новия адрес.";
                return RedirectToAction(nameof(AccountController.Profile), "Account", new { tab = "details" });
            }
            ModelState.AddModelError(string.Empty, result.Error ?? "Заявката за смяна на имейла не е записана.");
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
            if (result.Success) return View("EmailChangeConfirmed");
            ModelState.AddModelError(string.Empty, result.Error ?? AccountEmailRules.InvalidLink);
        }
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
                return View("~/Views/AccountEmail/Completed.cshtml", "Предишният имейл е възстановен. Влезте с него и с новата парола.");
            ModelState.AddModelError(string.Empty, result.Error ?? "Връзката е невалидна, изтекла или вече използвана.");
        }

        form.Password = form.ConfirmPassword = string.Empty;
        ClearPasswordValue(nameof(form.Password));
        ClearPasswordValue(nameof(form.ConfirmPassword));
        return View(form);
    }

    private void ClearPasswordValue(string field)
    {
        if (ModelState.TryGetValue(field, out var entry)) entry.RawValue = entry.AttemptedValue = null;
    }
}
