using Algara.Web.Authorization;
using Algara.Web.Services.Payments;
using Algara.Web.ViewModels.Admin;
using Microsoft.AspNetCore.Mvc;

namespace Algara.Web.Controllers;

public sealed partial class AdminPaymentsController
{
    [HttpPost("orders/{n:int}/corrections/{paymentN:long}/undo"), ValidateAntiForgeryToken]
    [RequirePermission("Payments.Correct")]
    public async Task<IActionResult> UndoCorrection([FromRoute] int n, [FromRoute] long paymentN,
        [FromForm] string version, [FromForm] Guid submissionId, [FromForm] string? reason, [FromForm] bool confirmUndo)
    {
        var error = ModelState.IsValid
            ? await service.UndoCorrectionAsync(n, paymentN, version, submissionId, reason, confirmUndo, User, HttpContext.RequestAborted)
            : "Невалидна заявка. Презаредете. / Invalid submission. Reload the page.";
        if (error == null)
        {
            TempData["Success"] = "Корекцията е отменена. / Correction cancelled.";
            return RedirectToAction(nameof(Order), null, new { n }, $"payment-{paymentN}");
        }

        // Do not bind the rejected undo ticket to the independent new-payment form.
        ModelState.Clear();
        var form = new PaymentForm
        {
            PaidOn = PaymentRules.Today(clock), UndoPaymentN = paymentN, UndoError = error,
            UndoReason = reason is { Length: <= 900 } ? reason : null
        };
        if (!await Fill(n, form)) return NotFound();
        form.Version = Convert.ToBase64String(form.Order.RowVersion);
        return View(nameof(Order), form);
    }
}
