using System.ComponentModel.DataAnnotations;
using Algara.Web.Localization;

namespace Algara.Web.ViewModels;

public sealed class ChangeLoginEmailForm
{
    [Required(ErrorMessageResourceType = typeof(AccessResources), ErrorMessageResourceName = nameof(AccessResources.EmailRequired))]
    [EmailAddress(ErrorMessageResourceType = typeof(AccessResources), ErrorMessageResourceName = nameof(AccessResources.EmailInvalid))]
    [StringLength(256, ErrorMessageResourceType = typeof(AccessResources), ErrorMessageResourceName = nameof(AccessResources.EmailLength))]
    public string Email { get; set; } = string.Empty;

    [Required(ErrorMessageResourceType = typeof(AccessResources), ErrorMessageResourceName = nameof(AccessResources.CurrentPasswordRequired))]
    [StringLength(1024, ErrorMessageResourceType = typeof(AccessResources), ErrorMessageResourceName = nameof(AccessResources.CurrentPasswordLength))]
    [DataType(DataType.Password)]
    public string CurrentPassword { get; set; } = string.Empty;
}
