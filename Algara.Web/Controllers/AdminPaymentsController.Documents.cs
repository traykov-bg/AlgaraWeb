using Algara.Data.Models;
using Algara.Identity.Authorization;
using Algara.Web.Services;
using Algara.Web.Services.Payments;
using Algara.Web.ViewModels.Admin;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Net.Http.Headers;

namespace Algara.Web.Controllers;

public sealed partial class AdminPaymentsController
{
    private const int DocumentRequestLimit = 6 * 1024 * 1024;
    private const string AttachmentDocumentField = "AttachmentDocument";

    [HttpGet("orders/{n:int}/payments/{paymentN:long}/document")]
    public async Task<IActionResult> PreviewDocument([FromRoute] int n, [FromRoute] long paymentN)
    {
        var file = await db.OrderPaymentDocuments.AsNoTracking()
            .Where(d => d.OrderPaymentN == paymentN && d.OrderPayment.OrderN == n)
            .Select(d => new { d.FileName, d.Contents }).SingleOrDefaultAsync(HttpContext.RequestAborted);
        if (file == null) return NotFound();

        var contentType = Path.GetExtension(file.FileName) switch
        {
            ".pdf" => "application/pdf",
            ".jpg" => "image/jpeg",
            ".png" => "image/png",
            ".webp" => "image/webp",
            _ => null
        };
        if (contentType == null) return NotFound();

        var disposition = new ContentDispositionHeaderValue("inline");
        disposition.SetHttpFileName(file.FileName);
        Response.GetTypedHeaders().ContentDisposition = disposition;
        Response.Headers["X-Content-Type-Options"] = "nosniff";
        Response.Headers["Content-Security-Policy"] = "frame-ancestors 'none'";
        Response.Headers["Referrer-Policy"] = "no-referrer";
        return File(file.Contents, contentType, enableRangeProcessing: true);
    }

    [HttpPost("orders/{n:int}/payments/{paymentN:long}/document"), ValidateAntiForgeryToken]
    [RequestSizeLimit(DocumentRequestLimit), RequestFormLimits(MultipartBodyLengthLimit = DocumentRequestLimit)]
    public async Task<IActionResult> AttachDocument([FromRoute] int n, [FromRoute] long paymentN, IFormFile? document,
        [FromServices] StaffAccessService access)
    {
        var ct = HttpContext.RequestAborted;
        var kind = await db.OrderPayments.AsNoTracking().Where(p => p.N == paymentN && p.OrderN == n)
            .Select(p => (PaymentEntryKind?)p.Kind).SingleOrDefaultAsync(ct);
        if (kind is not { } entryKind || PaymentService.DocumentPermission(entryKind) is not { } permission)
            return NotFound();
        if (!await access.HasPermissionAsync(User, permission, ct)) return Forbid();

        if (document == null)
            ModelState.AddModelError(AttachmentDocumentField, "Изберете документ за прикачване. / Select a document to attach.");
        else if (await PrepareDocumentAsync(document, AttachmentDocumentField) is { } prepared)
        {
            var error = await service.AttachDocumentAsync(n, paymentN, entryKind, prepared, User, ct);
            if (error == null)
            {
                TempData["Success"] = "Документът е прикачен. / Document attached.";
                return RedirectToAction(nameof(Order), null, new { n }, $"payment-{paymentN}");
            }
            ModelState.AddModelError(AttachmentDocumentField, error);
        }

        var form = new PaymentForm { PaidOn = PaymentRules.Today(clock), AttachmentPaymentN = paymentN };
        if (!await Fill(n, form)) return NotFound();
        form.Version = Convert.ToBase64String(form.Order.RowVersion);
        return View(nameof(Order), form);
    }

    private async Task<PreparedPrivateDocument?> PrepareDocumentAsync(IFormFile document, string field)
    {
        var ct = HttpContext.RequestAborted;
        if ((await Request.ReadFormAsync(ct)).Files.Count > 1)
        {
            ModelState.AddModelError(field, "Изберете един документ. / Select one document.");
            return null;
        }

        try
        {
            var images = HttpContext.RequestServices.GetRequiredService<ProductImageStorage>();
            return await PrivateDocumentUploads.PrepareAsync(document, images, ct);
        }
        catch (ProductImageValidationException)
        {
            ModelState.AddModelError(field, "Изберете валиден PDF или снимка (JPEG, PNG, WebP) до 5 MB. / Select a valid PDF or image (JPEG, PNG, WebP) up to 5 MB.");
            return null;
        }
    }
}
