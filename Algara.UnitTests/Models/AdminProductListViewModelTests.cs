using Algara.Web.ViewModels.Admin;

namespace Algara.UnitTests.Models;

public sealed class AdminProductListViewModelTests
{
    [Theory]
    [InlineData(null, "")]
    [InlineData(" 0 ", null)]
    [InlineData("1240", "1490")]
    [InlineData(" 12,25 ", "12.25")]
    [InlineData("", "9999999999999999.99")]
    public void PriceBounds_AcceptOptionalInclusiveLocalAndInvariantValues(string? lower, string? upper)
    {
        Assert.True(AdminProductListViewModel.TryPriceRange(lower, upper, out var from, out var to));
        if (string.IsNullOrWhiteSpace(lower)) Assert.Null(from);
        if (string.IsNullOrWhiteSpace(upper)) Assert.Null(to);
        if (lower?.Contains(',') == true)
        {
            Assert.Equal(12.25m, from);
            Assert.Equal(from, to);
        }
    }

    [Theory]
    [InlineData("1", "0.99")]
    [InlineData("-1", "")]
    [InlineData("1.234", "")]
    [InlineData("1,2.3", "")]
    [InlineData("", "1е5")]
    [InlineData("10000000000000000", null)]
    public void PriceBounds_RejectInvalidOrReversedRanges(string lower, string? upper)
        => Assert.False(AdminProductListViewModel.TryPriceRange(lower, upper, out _, out _));
}
