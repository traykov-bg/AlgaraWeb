using System.Globalization;
using System.Text;
using Algara.Identity.Models;
using Algara.Web.Localization;
using Algara.Web.Services;
using Algara.Web.Services.Withdrawals;
using Algara.Web.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;

namespace Algara.Web.Controllers;

[AllowAnonymous]
[Route("withdrawal")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[RequestSizeLimit(32768)]
public sealed class WithdrawalsController(WithdrawalService withdrawals, WithdrawalTokens tokens,
    IStringLocalizer<WithdrawalResources> text, ILogger<WithdrawalsController> log) : Controller
{
    public override void OnActionExecuting(ActionExecutingContext context)
    {
        Response.Headers["Referrer-Policy"] = "no-referrer";
        base.OnActionExecuting(context);
    }

    [HttpGet("")]
    public IActionResult Index([FromQuery] int? orderNumber) => View(new WithdrawalForm
    {
        // A convenience only. Never look up or disclose an order based on this number.
        Contract = orderNumber is > 0 ? orderNumber.Value.ToString(CultureInfo.InvariantCulture) : ""
    });

    [HttpPost("review"), ValidateAntiForgeryToken, EnableRateLimiting("ContractWithdrawals")]
    public IActionResult Review([FromForm] WithdrawalForm form)
    {
        form = WithdrawalRules.Normalize(form);
        ModelState.Clear();
        foreach (var field in WithdrawalRules.Errors(form))
            ModelState.AddModelError(field, text["Invalid" + field]);
        if (!ModelState.IsValid) return View(nameof(Index), form);

        var english = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "en";
        return View(new WithdrawalReview { Form = form, English = english, Token = tokens.Preview(form, english) });
    }

    [HttpPost("edit"), ValidateAntiForgeryToken]
    public IActionResult Edit([FromForm] string? token)
    {
        var draft = tokens.ReadPreview(token);
        return draft == null ? InvalidReview() : View(nameof(Index), draft.Form);
    }

    [HttpPost("confirm"), ValidateAntiForgeryToken, EnableRateLimiting("ContractWithdrawals")]
    public async Task<IActionResult> Confirm([FromForm] string? token, CancellationToken ct)
    {
        var draft = tokens.ReadPreview(token);
        if (draft == null) return InvalidReview();
        ContractWithdrawal row;
        try
        {
            row = await withdrawals.SubmitAsync(draft, ct);
        }
        catch (Exception ex) when (ex is DbUpdateException or System.Data.Common.DbException or TimeoutException
            or System.Security.Cryptography.CryptographicException)
        {
            log.LogError("Cannot confirm contract withdrawal ({ErrorType}).", ex.GetType().Name);
            ModelState.AddModelError(string.Empty, text["SaveFailed"]);
            return View(nameof(Review), new WithdrawalReview { Form = draft.Form, English = draft.English, Token = token! });
        }

        return ReceivedView(row, tokens.Download(row.Id));
    }

    [HttpPost("resume"), ValidateAntiForgeryToken]
    public async Task<IActionResult> Resume([FromForm(Name = "withdrawalToken")] string? token, CancellationToken ct)
    {
        if (tokens.ReadPreview(token) is { } draft)
        {
            var english = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "en";
            return View(nameof(Review), new WithdrawalReview
            {
                Form = draft.Form, English = english, Token = tokens.Translate(draft, english)
            });
        }
        if (tokens.ReadDownload(token) is Guid id && await withdrawals.FindAsync(id, ct) is { } row)
            return ReceivedView(row, token!);
        return InvalidReview();
    }

    private ViewResult ReceivedView(ContractWithdrawal row, string downloadToken) =>
        View("Received", new WithdrawalReceipt
        {
            Reference = row.Reference, SubmittedAtSofia = OrderTime.InSofia(row.SubmittedAtUtc),
            Form = new WithdrawalForm { Name = row.Name, Contract = row.Contract, Email = row.Email, Items = row.Items },
            English = row.English, DownloadToken = downloadToken,
            MailAccepted = row.EmailMessage.State == EmailOutboxStates.Accepted,
            MailFailed = row.EmailMessage.State is EmailOutboxStates.Failed or EmailOutboxStates.Cancelled
        });

    [HttpPost("download"), ValidateAntiForgeryToken]
    public async Task<IActionResult> Download([FromForm] string? token, CancellationToken ct)
    {
        if (tokens.ReadDownload(token) is not Guid id) return NotFound();
        var copy = await withdrawals.ReceiptAsync(id, ct);
        if (copy == null) return NotFound();
        return File([.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(copy)],
            "text/plain; charset=utf-8", $"WD-{id:N}.txt");
    }

    private IActionResult InvalidReview()
    {
        ModelState.Clear();
        ModelState.AddModelError(string.Empty, text["InvalidReview"]);
        return View(nameof(Index), new WithdrawalForm());
    }
}
