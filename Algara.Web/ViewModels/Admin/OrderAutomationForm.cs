using System.ComponentModel.DataAnnotations;
using Algara.Data.Models;
using Algara.Web.Services.Shipping;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace Algara.Web.ViewModels.Admin;

public sealed class OrderAutomationForm : IValidatableObject
{
    [Required, StringLength(12)] public string ExpectedVersion { get; set; } = "";
    [BindRequired] public bool AutoCancel { get; set; }
    [BindRequired, Range(1, 365, ErrorMessage = "Изберете срок от 1 до 365 дни.")]
    public int ExpiryDays { get; set; }
    [BindRequired, Range(0, 8759, ErrorMessage = "Въведете цяло число часове от 0 до 8759.")]
    public int ReminderHours { get; set; }
    [BindRequired] public bool AutoConfirm { get; set; }
    [BindRequired] public bool NotifyOverdue { get; set; }

    public static OrderAutomationForm From(OrderAutomationSettings settings) => new()
    {
        ExpectedVersion = DeliverySettingsService.Version(settings.RowVersion),
        AutoCancel = settings.AutoCancel, ExpiryDays = settings.ExpiryDays, ReminderHours = settings.ReminderHours,
        AutoConfirm = settings.AutoConfirm, NotifyOverdue = settings.NotifyOverdue
    };

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (ReminderHours >= ExpiryDays * 24)
            yield return new("Напомнянето трябва да е по-кратко от целия срок. За изключване въведете 0 часа.",
                [nameof(ReminderHours)]);
    }
}
