using Microsoft.AspNetCore.Mvc.ModelBinding.Validation;
using System.ComponentModel.DataAnnotations;

namespace Algara.Web.ViewModels
{
    /// <summary>
    /// За задължителни bool полета (напр. "приемам условията"). Заменя
    /// неработещия [Range(typeof(bool), "true", "true")] трик — jQuery validate
    /// не разбира булеви стойности в range адаптера.
    /// </summary>
    [AttributeUsage(AttributeTargets.Property)]
    public class MustBeTrueAttribute : ValidationAttribute, IClientModelValidator
    {
        public override bool IsValid(object? value) => value is bool b && b;

        public void AddValidation(ClientModelValidationContext context)
        {
            context.Attributes.TryAdd("data-val", "true");
            var message = ErrorMessageResourceType != null
                ? FormatErrorMessage(context.ModelMetadata.GetDisplayName())
                : ErrorMessage ?? "Трябва да потвърдите.";
            context.Attributes.TryAdd("data-val-mustbetrue", message);
            // jQuery Validate checks the HTML required attribute before custom checkbox rules.
            context.Attributes.TryAdd("data-msg-required", message);
        }
    }
}
