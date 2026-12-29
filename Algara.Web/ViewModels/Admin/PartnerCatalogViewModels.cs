using System.ComponentModel.DataAnnotations;
using Algara.Data.Models;
using Algara.Web.Services.Checkout;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.ModelBinding.Validation;
using Microsoft.AspNetCore.Mvc.Rendering;

namespace Algara.Web.ViewModels.Admin;

public abstract class CatalogEditForm
{
    public int? N { get; set; }
    public string? RowVersion { get; set; }
    [BindNever, ValidateNever] public List<PartnerCatalogChange> History { get; set; } = [];
}

public sealed class PartnerForm : CatalogEditForm, IValidatableObject
{
    [StringLength(32)] public string? Code { get; set; }
    [Required(ErrorMessage = "Въведете име на обекта."), StringLength(400)] public string SiteName { get; set; } = string.Empty;
    public int? CompanyPartnerN { get; set; }
    public bool IsCompany { get; set; }
    public bool ConfirmCompanyRemoval { get; set; }
    [StringLength(2)] public string? CountryCode { get; set; }
    [StringLength(20)] public string? RegistrationType { get; set; }
    [StringLength(64)] public string? RegistrationNumber { get; set; }
    [StringLength(64)] public string? VatNumber { get; set; }
    [StringLength(160)] public string? TransferRecipient { get; set; }
    [StringLength(64)] public string? TransferIban { get; set; }
    [StringLength(120)] public string? TransferBank { get; set; }
    [StringLength(11)] public string? TransferBic { get; set; }
    public bool TransferFieldsPresent { get; set; }
    [BindNever, ValidateNever] public bool WasCompany { get; set; }
    [BindNever, ValidateNever] public bool IsStore { get; set; }
    [BindNever, ValidateNever] public bool IsOwnCompany { get; set; }
    [BindNever, ValidateNever] public int SiteCount { get; set; }
    public bool HasSites => SiteCount > 0;
    [BindNever, ValidateNever] public bool CanEditCompany { get; set; }
    [BindNever, ValidateNever] public bool CanCreateCompany { get; set; }
    [BindNever, ValidateNever] public string? CompanyName { get; set; }
    [Range(0, int.MaxValue)] public int GroupN { get; set; }
    [StringLength(50)] public string? Phone { get; set; }
    [EmailAddress, StringLength(256)] public string? Email { get; set; }
    [StringLength(200)] public string? ContactPerson { get; set; }
    [StringLength(150)] public string? City { get; set; }
    [StringLength(1500)] public string? Address { get; set; }
    [StringLength(4000)] public string? Notes { get; set; }
    public bool IsActive { get; set; } = true;
    [BindNever, ValidateNever] public List<SelectListItem> Companies { get; set; } = [];
    [BindNever, ValidateNever] public List<SelectListItem> Groups { get; set; } = [];
    [BindNever, ValidateNever] public bool CanViewLinkedAccounts { get; set; }
    [BindNever, ValidateNever] public bool CanManageInvitations { get; set; }
    [BindNever, ValidateNever] public List<PartnerLinkedAccountViewModel> LinkedAccounts { get; set; } = [];
    [BindNever, ValidateNever] public int LinkedAccountsPage { get; set; } = 1;
    [BindNever, ValidateNever] public bool HasMoreLinkedAccounts { get; set; }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        var iban = TransferAccount.Normalize(TransferIban);
        var recipient = TransferRecipient?.Trim();
        if (iban.Length != 0 || !string.IsNullOrEmpty(recipient) ||
            !string.IsNullOrWhiteSpace(TransferBank) || !string.IsNullOrWhiteSpace(TransferBic))
        {
            if (string.IsNullOrEmpty(recipient) || recipient.Any(char.IsControl))
                yield return new("Въведете титуляр на сметката.", [nameof(TransferRecipient)]);
            if (!TransferAccount.ValidIban(iban))
                yield return new("Проверете номера на банковата сметка (IBAN).", [nameof(TransferIban)]);
            if (!TransferAccount.ValidBic(TransferBic?.Trim().ToUpperInvariant()))
                yield return new("Проверете BIC кода. Той съдържа 8 или 11 знака.", [nameof(TransferBic)]);
            if (TransferBank?.Any(char.IsControl) == true)
                yield return new("Въведете името на банката на един ред.", [nameof(TransferBank)]);
        }
        if (IsCompany)
        {
            if (CompanyPartnerN.HasValue)
                yield return new("Титулярят не може да принадлежи към друга фирма.", [nameof(CompanyPartnerN)]);
            if (CountryCode is not { Length: 2 } || !CountryCode.All(char.IsAsciiLetter))
                yield return new("Въведете двубуквен код за държавата на регистрация.", [nameof(CountryCode)]);
            if (RegistrationType is not ("EIK" or "BULSTAT" or "FOREIGN"))
                yield return new("Изберете вид регистрация.", [nameof(RegistrationType)]);
        }
        else if (CompanyPartnerN.HasValue && CompanyPartnerN == N)
            yield return new("Изберете фирма титуляр.", [nameof(CompanyPartnerN)]);
        if (!string.IsNullOrWhiteSpace(Code) && !PartnerCatalogRules.IsCode(Code.Trim()))
            yield return new("Кодът трябва да съдържа до 32 цифри. Водещите нули се запазват.", [nameof(Code)]);
        if (!PartnerCatalogRules.TryPartnerPhone(Phone, out _))
            yield return new("Въведете един телефон: български с начална 0 или международен с + / 00. При липса оставете празно или въведете 0.", [nameof(Phone)]);
    }
}

public sealed class PartnerGroupForm : CatalogEditForm
{
    [Required, StringLength(150)] public string Name { get; set; } = string.Empty;
    public int? ParentN { get; set; }
    [BindNever, ValidateNever] public List<SelectListItem> Parents { get; set; } = [];
}

public sealed record PartnerGroupRow(int N, string Name, string Path, int Depth, int Count, int? ParentN = null, string RowVersion = "")
{
    public static List<PartnerGroupRow> BuildTree(IEnumerable<PartnerGroup> groups, IReadOnlyDictionary<int, int>? directCounts = null)
    {
        var rows = new List<PartnerGroupRow>();
        var children = groups.OrderBy(g => g.Name, StringComparer.Create(System.Globalization.CultureInfo.GetCultureInfo("bg-BG"), true))
            .ThenBy(g => g.N).ToLookup(g => g.ParentN);
        var pending = new Stack<(PartnerGroup Group, string Prefix, int Depth)>(children[null].Reverse().Select(g => (g, "", 0)));
        var rowIndexes = new Dictionary<int, int>();
        while (pending.TryPop(out var item))
        {
            if (!rowIndexes.TryAdd(item.Group.N, rows.Count)) continue;
            var path = item.Prefix + item.Group.Name;
            rows.Add(new(item.Group.N, item.Group.Name, path, item.Depth, directCounts?.GetValueOrDefault(item.Group.N) ?? 0,
                item.Group.ParentN, Convert.ToBase64String(item.Group.RowVersion)));
            foreach (var child in children[item.Group.N].Reverse()) pending.Push((child, path + " / ", item.Depth + 1));
        }

        if (directCounts == null) return rows;
        // Parents precede their children. In reverse order each subtree contributes its total exactly once.
        for (var i = rows.Count - 1; i >= 0; i--)
        {
            var row = rows[i];
            if (row.ParentN is not int parentN || row.Count == 0) continue;
            var parentIndex = rowIndexes[parentN];
            var parent = rows[parentIndex];
            rows[parentIndex] = parent with { Count = parent.Count + row.Count };
        }
        return rows;
    }
}

public sealed class PartnerListModel
{
    public string? Kind { get; set; }
    public int? SelectedPartnerN { get; set; }
    public Dictionary<int, List<Partner>> Sites { get; set; } = [];
    public string MoveSelectionKey { get; set; } = string.Empty;
    public List<Partner> Items { get; set; } = [];
    public List<PartnerGroupRow> Groups { get; set; } = [];
    public List<SelectListItem> Companies { get; set; } = [];
    public string? Search { get; set; }
    public bool? Active { get; set; }
    public int? CompanyPartnerN { get; set; }
    // Null is the initial tree. Zero is an explicit selection of its root group.
    public int? GroupN { get; set; }
    public bool IncludeChildren { get; set; }
    // Only an explicit switch choice goes in the URL. A search temporarily opens the list.
    public bool? All { get; set; }
    public bool ShowAll => All ?? !string.IsNullOrWhiteSpace(Search);
    // In tree view only a selected group can display rows. Filters still update the counts.
    public bool GroupsOnly => !ShowAll && !GroupN.HasValue;
    public int Page { get; set; }
    public int TotalPages { get; set; }
    public int Total { get; set; }
}

public sealed record PartnerDetailsModel(Partner Partner, PartnerForm Accounts)
{
    public List<Partner> Sites { get; init; } = [];
}
