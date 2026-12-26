using Algara.Data.Models;
using Algara.Web.Authorization;
using Algara.Web.Services.Warehouse;
using Algara.Web.ViewModels.Admin;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Algara.Web.Controllers;

public partial class AdminController
{
    [HttpGet("documents/prepare/recipient")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    [RequirePermission("Settings.Manage", "Partners.View", "Partners.Create", "Orders.View", "Payments.View")]
    public async Task<IActionResult> SaleRecipient()
    {
        if (!await CanAsync("Orders.Create") && !await CanAsync("Orders.ChangeStatus")) return Forbid();
        ViewData["SaleRecipient"] = true;
        return await PartnerCreate(isCompany: await CanCreateCompany());
    }

    [HttpPost("documents/prepare/recipient"), ValidateAntiForgeryToken]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    [RequirePermission("Settings.Manage", "Partners.View", "Partners.Create", "Orders.View", "Payments.View")]
    public async Task<IActionResult> SaleRecipient([FromForm] PartnerForm form,
        [FromServices] SalesQueries queries, CancellationToken ct)
    {
        if (!await CanAsync("Orders.Create") && !await CanAsync("Orders.ChangeStatus")) return Forbid();
        ViewData["SaleRecipient"] = true;
        return await SaveInvoiceRecipientAsync(null, null, form, queries, ct);
    }

    [HttpGet("documents/external-sales/{receiptN:int}/recipient")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    [RequirePermission("Settings.Manage", "Partners.View", "Partners.Create", "Orders.View", "Payments.View")]
    public async Task<IActionResult> ExternalSaleRecipient([FromRoute] int receiptN, int? methodN,
        [FromServices] SalesQueries queries, CancellationToken ct)
    {
        if (!await queries.IsInvoiceSourceAsync(receiptN, ct, externalSale: true)) return NotFound();
        SetExternalSaleRecipient(receiptN, methodN);
        return await PartnerCreate();
    }

    [HttpPost("documents/external-sales/{receiptN:int}/recipient"), ValidateAntiForgeryToken]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    [RequirePermission("Settings.Manage", "Partners.View", "Partners.Create", "Orders.View", "Payments.View")]
    public async Task<IActionResult> ExternalSaleRecipient([FromRoute] int receiptN, int? methodN,
        [FromForm] PartnerForm form, [FromServices] SalesQueries queries, CancellationToken ct)
    {
        if (!await queries.IsInvoiceSourceAsync(receiptN, ct, externalSale: true)) return NotFound();
        SetExternalSaleRecipient(receiptN, methodN);
        return await SaveInvoiceRecipientAsync(receiptN, null, form, queries, ct, external: true, methodN: methodN);
    }

    private void SetExternalSaleRecipient(int receiptN, int? methodN)
    {
        ViewData["InvoiceReceiptN"] = receiptN;
        ViewData["ExternalSale"] = true;
        ViewData["SaleMethodN"] = methodN;
    }

    [HttpGet("documents/external-advances/{paymentN:long}/recipient")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    [RequirePermission("Settings.Manage", "Partners.View", "Partners.Create", "Orders.View", "Payments.View")]
    public async Task<IActionResult> ExternalAdvanceRecipient([FromRoute] long paymentN, int? methodN,
        [FromServices] SalesQueries queries, CancellationToken ct)
    {
        if (!await queries.IsExternalAdvanceSourceAsync(paymentN, ct)) return NotFound();
        SetExternalRecipient(paymentN, methodN);
        return await PartnerCreate();
    }

    [HttpPost("documents/external-advances/{paymentN:long}/recipient"), ValidateAntiForgeryToken]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    [RequirePermission("Settings.Manage", "Partners.View", "Partners.Create", "Orders.View", "Payments.View")]
    public async Task<IActionResult> ExternalAdvanceRecipient([FromRoute] long paymentN, int? methodN,
        [FromForm] PartnerForm form, [FromServices] SalesQueries queries, CancellationToken ct)
    {
        if (!await queries.IsExternalAdvanceSourceAsync(paymentN, ct)) return NotFound();
        SetExternalRecipient(paymentN, methodN);
        return await SaveInvoiceRecipientAsync(null, paymentN, form, queries, ct, external: true, methodN: methodN);
    }

    private void SetExternalRecipient(long paymentN, int? methodN)
    {
        ViewData["InvoicePaymentN"] = paymentN;
        ViewData["ExternalAdvance"] = true;
        ViewData["SaleMethodN"] = methodN;
    }

    [HttpGet("documents/advances/{paymentN:long}/recipient")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    [RequirePermission("Settings.Manage", "Partners.View", "Partners.Create", "Orders.View", "Payments.View")]
    public async Task<IActionResult> AdvanceRecipient([FromRoute] long paymentN, [FromServices] SalesQueries queries,
        CancellationToken ct)
    {
        if (!await queries.IsAdvanceSourceAsync(paymentN, ct)) return NotFound();
        ViewData["InvoicePaymentN"] = paymentN;
        return await PartnerCreate();
    }

    [HttpPost("documents/advances/{paymentN:long}/recipient"), ValidateAntiForgeryToken]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    [RequirePermission("Settings.Manage", "Partners.View", "Partners.Create", "Orders.View", "Payments.View")]
    public async Task<IActionResult> AdvanceRecipient([FromRoute] long paymentN, [FromForm] PartnerForm form,
        [FromServices] SalesQueries queries, CancellationToken ct)
    {
        if (!await queries.IsAdvanceSourceAsync(paymentN, ct)) return NotFound();
        ViewData["InvoicePaymentN"] = paymentN;
        return await SaveInvoiceRecipientAsync(null, paymentN, form, queries, ct);
    }

    [HttpGet("documents/{receiptN:int}/recipient")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    [RequirePermission("Settings.Manage", "Partners.View", "Partners.Create", "Orders.View", "Payments.View")]
    public async Task<IActionResult> InvoiceRecipient([FromRoute] int receiptN, [FromServices] SalesQueries queries,
        CancellationToken ct)
    {
        if (!await queries.IsInvoiceSourceAsync(receiptN, ct)) return NotFound();
        ViewData["InvoiceReceiptN"] = receiptN;
        return await PartnerCreate();
    }

    [HttpPost("documents/{receiptN:int}/recipient"), ValidateAntiForgeryToken]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    [RequirePermission("Settings.Manage", "Partners.View", "Partners.Create", "Orders.View", "Payments.View")]
    public async Task<IActionResult> InvoiceRecipient([FromRoute] int receiptN, [FromForm] PartnerForm form,
        [FromServices] SalesQueries queries, CancellationToken ct)
    {
        if (!await queries.IsInvoiceSourceAsync(receiptN, ct)) return NotFound();
        ViewData["InvoiceReceiptN"] = receiptN;
        return await SaveInvoiceRecipientAsync(receiptN, null, form, queries, ct);
    }

    private async Task<IActionResult> SaveInvoiceRecipientAsync(int? receiptN, long? paymentN, PartnerForm form,
        SalesQueries queries, CancellationToken ct, bool external = false, int? methodN = null)
    {
        if (await queries.CompanyAsync(ct) is not { } company) return NotFound();
        if (!form.IsActive || form.CompanyPartnerN == company.N)
            ModelState.AddModelError("", "Получателят трябва да е активен контрагент извън собствената фирма.");

        // Use the ordinary locked, audited catalog insert and its duplicate checks.
        var result = await PartnerCreate(form);
        if (result is RedirectToActionResult redirect && redirect.RouteValues?["partnerN"] is int id)
        {
            if (receiptN == null && paymentN == null)
            {
                if (Request.Headers["X-Requested-With"] != "XMLHttpRequest") return result;
                var recipient = await queries.Customers(company.N).Where(p => p.N == id)
                    .Select(p => new WarehouseOption(p.N, p.SiteName)).SingleOrDefaultAsync(ct);
                return recipient == null ? NotFound() : Json(recipient);
            }
            if (external && receiptN.HasValue)
                return RedirectToAction(nameof(AdminSalesController.ExternalSale), "AdminSales",
                    new { n = receiptN, recipientN = id, methodN });
            if (external)
                return RedirectToAction(nameof(AdminSalesController.ExternalAdvance), "AdminSales",
                    new { paymentN, recipientN = id, methodN });
            return paymentN.HasValue
                ? RedirectToAction(nameof(AdminSalesController.Advance), "AdminSales", new { paymentN, recipientN = id })
                : RedirectToAction(nameof(AdminSalesController.Invoice), "AdminSales", new { n = receiptN, recipientN = id });
        }

        if (result is ViewResult && !ModelState.IsValid)
        {
            var name = PartnerCatalogRules.Key(form.SiteName);
            var registration = form.IsCompany ? PartnerCatalogRules.Identifier(form.RegistrationNumber) : null;
            var country = form.CountryCode?.ToUpperInvariant();
            var code = form.Code?.Trim();
            ViewData["InvoiceMatches"] = await queries.Customers(company.N).AsNoTracking()
                .Where(p => p.NormalizedSiteName == name || p.Code == code || registration != null &&
                    p.CountryCode == country && p.RegistrationType == form.RegistrationType && p.RegistrationNumber == registration)
                .OrderBy(p => p.N).Take(5).Select(p => new WarehouseOption(p.N, p.SiteName)).ToListAsync(ct);
        }
        return result;
    }
}
