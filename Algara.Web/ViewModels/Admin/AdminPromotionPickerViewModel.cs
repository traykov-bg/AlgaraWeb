namespace Algara.Web.ViewModels.Admin;

public sealed class AdminPromotionPickerViewModel
{
    public List<AdminPromotionProductRowViewModel> ProductRows { get; set; } = new();
    public int Page { get; set; }
    public bool HasNext { get; set; }
}
