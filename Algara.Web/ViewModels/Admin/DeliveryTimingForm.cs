using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace Algara.Web.ViewModels.Admin;

public sealed class DeliveryTimingForm
{
    [Required(ErrorMessage = "Липсва версия на настройките. Презаредете страницата.")]
    public string? ExpectedVersion { get; set; }

    [Display(Name = "Изработка"), BindRequired]
    [Range(1, 180, ErrorMessage = "Въведете от 1 до 180 работни дни за изработка.")]
    public int ManufacturingDays { get; set; }

    [Display(Name = "Транспорт от Алгара"), BindRequired]
    [Range(1, 60, ErrorMessage = "Въведете от 1 до 60 работни дни за собствен транспорт.")]
    public int TransportDays { get; set; }

    [Display(Name = "Доставка с куриер"), BindRequired]
    [Range(1, 60, ErrorMessage = "Въведете от 1 до 60 работни дни за куриер.")]
    public int CourierDays { get; set; }

    [Display(Name = "Подготовка за вземане"), BindRequired]
    [Range(0, 60, ErrorMessage = "Въведете от 0 до 60 работни дни за подготовка.")]
    public int PickupDays { get; set; }

    [Display(Name = "Събота също е работен ден"), BindRequired]
    public bool Saturday { get; set; }

    [Display(Name = "Допълнителни почивни дни"), BindRequired]
    [StringLength(2000, ErrorMessage = "Въведете до 120 почивни дни.")]
    public string? ClosedDates { get; set; }

    [BindNever] public DateOnly PreviewDate { get; set; }
    [BindNever] public List<TimingChange> History { get; set; } = [];
}

public sealed record TimingChange(string Actor, DateTime AtUtc);
