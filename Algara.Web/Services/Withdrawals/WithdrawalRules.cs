using Algara.Web.Services.Email;
using Algara.Web.ViewModels;

namespace Algara.Web.Services.Withdrawals;

internal static class WithdrawalRules
{
    internal static WithdrawalForm Normalize(WithdrawalForm form) => new()
    {
        Name = form.Name?.Trim(' ') ?? "",
        Contract = form.Contract?.Trim(' ') ?? "",
        Email = form.Email?.Trim(' ') ?? "",
        Items = string.IsNullOrWhiteSpace(form.Items) ? null : form.Items.ReplaceLineEndings("\n").Trim()
    };

    internal static IEnumerable<string> Errors(WithdrawalForm form)
    {
        if (!ValidLine(form.Name, 120)) yield return nameof(form.Name);
        if (!ValidLine(form.Contract, 160)) yield return nameof(form.Contract);
        if (!ValidLine(form.Email, 160) || !EmailOutboxFactory.IsMailbox(form.Email)) yield return nameof(form.Email);
        if (form.Items is { } items && (items.Length > 400 || items.Any(c => c != '\n' && Invalid(c))))
            yield return nameof(form.Items);
    }

    private static bool ValidLine(string? value, int limit) =>
        !string.IsNullOrWhiteSpace(value) && value.Length <= limit && !value.Any(Invalid);

    private static bool Invalid(char c) => char.IsControl(c) || c is '\u2028' or '\u2029';
}
