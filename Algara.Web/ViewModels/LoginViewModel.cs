using Algara.Web.Localization;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;

namespace Algara.Web.ViewModels
{
    public class LoginViewModel
    {
        [Required(ErrorMessageResourceType = typeof(AccessResources), ErrorMessageResourceName = nameof(AccessResources.EmailRequired))]
        [EmailAddress(ErrorMessageResourceType = typeof(AccessResources), ErrorMessageResourceName = nameof(AccessResources.EmailInvalid))]
        public string Email { get; set; } = string.Empty;

        [Required(ErrorMessageResourceType = typeof(AccessResources), ErrorMessageResourceName = nameof(AccessResources.PasswordRequired))]
        [DataType(DataType.Password)]
        [DisplayName("Парола")]
        public string Password { get; set; } = string.Empty;

        public bool RememberMe { get; set; } = false;

        /// <summary>
        /// Разлика в минути от UTC — попълва се от JavaScript при зареждане на страницата.
        /// Пример: UTC+2 → +120
        /// </summary>
        public int? TimeZoneOffset { get; set; }
    }
}
