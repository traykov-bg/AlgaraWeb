using System.Collections;
using System.Globalization;
using System.Resources;
using System.Text;
using System.Text.RegularExpressions;
using Algara.Web.Localization;

namespace Algara.UnitTests.Services;

public sealed class CustomerOrderCopyTests
{
    private static ResourceManager Resources(Type type) =>
        new($"Algara.Web.Resources.Localization.{type.Name}", type.Assembly);

    [Theory]
    [InlineData("bg-BG", "Срокът започва след потвърждение на поръчката.")]
    [InlineData("en-GB", "The lead time starts once the order is confirmed.")]
    public void LeadTimeStartsAtConfirmationAcrossCustomerScreens(string language, string sentence)
    {
        var culture = CultureInfo.GetCultureInfo(language);
        Assert.Equal(sentence, Resources(typeof(CatalogResources)).GetString("TimingStart", culture));
        Assert.Equal(sentence, Resources(typeof(CatalogResources)).GetString("DeliveryConfirmationStart", culture));
        Assert.Equal(sentence, Resources(typeof(CheckoutResources)).GetString("TimingStarts", culture));
        Assert.Equal(sentence, Resources(typeof(ProfileResources)).GetString("LeadTimeAfterConfirmation", culture));
        Assert.StartsWith(sentence, Resources(typeof(SplitRequestResources)).GetString("BeforeConfirmation", culture));
    }

    [Theory]
    [InlineData(typeof(CatalogResources))]
    [InlineData(typeof(CartResources))]
    [InlineData(typeof(CheckoutResources))]
    [InlineData(typeof(InformationResources))]
    [InlineData(typeof(InquiryResources))]
    [InlineData(typeof(ProfileResources))]
    [InlineData(typeof(ShippingResources))]
    [InlineData(typeof(SplitRequestResources))]
    public void BothLanguagesHaveTheSameKeysAndFormatArguments(Type type)
    {
        var manager = Resources(type);
        // Inspect both resource sets without falling back to Bulgarian for missing translations.
        var bg = manager.GetResourceSet(CultureInfo.InvariantCulture, true, false)!;
        var en = manager.GetResourceSet(CultureInfo.GetCultureInfo("en"), true, false)!;
        Assert.NotNull(bg);
        Assert.NotNull(en);
        Assert.Equal(bg.Cast<DictionaryEntry>().Select(x => (string)x.Key).Order(StringComparer.Ordinal),
            en.Cast<DictionaryEntry>().Select(x => (string)x.Key).Order(StringComparer.Ordinal));
        foreach (DictionaryEntry item in bg)
        {
            var key = (string)item.Key;
            var first = (string)item.Value!;
            var second = en.GetString(key)!;
            Assert.False(string.IsNullOrWhiteSpace(first) || string.IsNullOrWhiteSpace(second), $"{type.Name}.{key}");
            Assert.True(Arguments(first).SequenceEqual(Arguments(second)), $"{type.Name}.{key}");
        }
    }

    private static IEnumerable<string> Arguments(string value)
    {
        _ = CompositeFormat.Parse(value);
        return Regex.Matches(value, @"(?<!\{)\{(\d+)").Select(match => match.Groups[1].Value).Distinct().Order();
    }
}
