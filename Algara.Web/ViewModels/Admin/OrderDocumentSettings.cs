using Algara.Web.Services.Warehouse;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace Algara.Web.ViewModels.Admin;

public sealed class OrderDocumentSettings
{
    [BindNever, Microsoft.AspNetCore.Mvc.ModelBinding.Validation.ValidateNever]
    public OrderAutomationForm Automation { get; set; } = new();
    [BindRequired] public int CompanyN { get; set; }
    [BindRequired] public OrderDocumentMode OriginalMode { get; set; }
    [BindRequired] public bool StockDocumentsEnabled { get; set; }
    [BindRequired] public bool AccountingDocumentsEnabled { get; set; }
    [BindNever] public string? CompanyName { get; set; }
    [BindNever] public bool Active { get; set; }
    [BindNever] public int? PendingHandovers { get; set; }

    public bool Valid => CompanyN > 0 && Enum.IsDefined(OriginalMode) &&
        (StockDocumentsEnabled || !AccountingDocumentsEnabled);
    public bool EnablingAccounting => Valid && AccountingDocumentsEnabled && OriginalMode != OrderDocumentMode.Accounting;
}
