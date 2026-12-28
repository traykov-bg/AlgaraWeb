using Algara.Web.Services.Warehouse;
using Algara.Web.ViewModels.Admin;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Filters;

namespace Algara.Web.Controllers;

public sealed partial class AdminSalesController
{
    // Both navigation and direct requests use the same operation list. Reading an issued
    // document, printing, collecting money and converting an existing proforma stay available.
    internal static OrderDocumentMode RequiredMode(string? action) => action switch
    {
        nameof(Orders) or nameof(Receipts) or nameof(Prepare) or nameof(Credit) or nameof(Products) or
        nameof(Customers) or nameof(Preview) or nameof(Issue) or nameof(Handover) or nameof(IssueHandover) or
        nameof(CancelHandover) or nameof(ConfirmCancelHandover) => OrderDocumentMode.Stock,

        nameof(HistoricalInvoice) or nameof(PreviewHistoricalInvoice) or nameof(ConfirmHistoricalInvoice) or
        nameof(DeferHistoricalInvoice) or nameof(InvoiceReceipts) or nameof(Invoice) or nameof(IssueInvoice) or nameof(Advances) or
        nameof(Advance) or nameof(IssueAdvance) or nameof(CreditFromInvoice) or nameof(CreditNotes) or
        nameof(CreditNote) or nameof(IssueCreditNote) or nameof(DebitNote) or nameof(PreviewDebitNote) or
        nameof(IssueDebitNote) or nameof(CombinedInvoice) or nameof(PreviewCombinedInvoice) or
        nameof(IssueCombinedInvoice) or nameof(Standalone) or nameof(PreviewStandalone) or
        nameof(IssueStandalone) or nameof(StandaloneProducts) or nameof(StandaloneRecipient) or
        nameof(Proforma) or nameof(PreviewProforma) or nameof(IssueProforma) or nameof(CancelInvoice) or
        nameof(CancelPreview) or nameof(CancelConfirm) or nameof(ExternalAdvance) or nameof(ExternalAdvances) or
        nameof(CheckExternalAdvanceNumber) or nameof(RegisterExternalAdvance) or nameof(ExternalSale) or
        nameof(ExternalSales) or nameof(RegisterExternalSale) or nameof(ExternalCreditNote) or
        nameof(ExternalCreditNotes) or nameof(RegisterExternalCreditNote) or nameof(CloseSalesReport)
            => OrderDocumentMode.Accounting,

        _ => OrderDocumentMode.OrdersOnly
    };

    [NonAction]
    public override async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        var required = RequiredMode(((ControllerActionDescriptor)context.ActionDescriptor).ActionName);
        if (context.ActionArguments.Values.OfType<SaleInput>().Any(i => i.IssueInvoice || i.IssueCreditNote))
            required = OrderDocumentMode.Accounting;

        if (required != OrderDocumentMode.OrdersOnly &&
            OrderDocumentModes.BlockReason(await OrderDocumentModes.ForRequestAsync(context.HttpContext), required) is string reason)
        {
            context.Result = Conflict(reason);
            return;
        }
        await base.OnActionExecutionAsync(context, next);
    }
}
