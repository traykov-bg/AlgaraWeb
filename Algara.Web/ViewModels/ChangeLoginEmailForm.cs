using System.ComponentModel.DataAnnotations;

namespace Algara.Web.ViewModels;

public sealed class ChangeLoginEmailForm
{
    [Required(ErrorMessage = "Въведете новия имейл."), EmailAddress(ErrorMessage = "Невалиден имейл адрес."), StringLength(256)]
    public string Email { get; set; } = string.Empty;

    [Required(ErrorMessage = "Въведете текущата парола."), StringLength(1024), DataType(DataType.Password)]
    public string CurrentPassword { get; set; } = string.Empty;
}
