using System.Globalization;
using Algara.Web.Localization;
using Algara.Web.Services.Payments;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;

namespace Algara.UnitTests.Services;

public sealed class DeliveryFaqTests
{
    [Theory]
    [InlineData("bg-BG", "капаро", "общата сума", "услуги", "наложен платеж", "номера на поръчката")]
    [InlineData("en-GB", "deposit", "order total", "services", "cash on delivery", "order number")]
    public void CartAndFaqExplainTheDepositAndShowTheConfiguredCashLimit(string locale, string deposit,
        string total, string services, string collection, string orderNumber)
    {
        var culture = CultureInfo.CurrentCulture;
        var uiCulture = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(locale);
            using var provider = new ServiceCollection().AddLogging()
                .AddLocalization(options => options.ResourcesPath = "Resources").BuildServiceProvider();
            var faq = provider.GetRequiredService<IStringLocalizer<CatalogResources>>();
            var cart = provider.GetRequiredService<IStringLocalizer<CartResources>>();

            var hint = cart["ManufactureDeposit"].Value;
            var terms = faq["DeliveryDepositTerms"].Value;
            Assert.Contains(deposit, hint);
            Assert.Contains(total, hint);
            Assert.Contains(deposit, terms);
            Assert.Contains(total, terms);
            Assert.Contains(services, terms);

            var limit = faq["DeliveryPaymentLimit", CashPaymentLimit.Threshold].Value;
            Assert.Contains(CashPaymentLimit.Threshold.ToString("N0", CultureInfo.CurrentCulture), limit);
            Assert.Contains(collection, limit);
            Assert.Contains(orderNumber, faq["DeliveryDelayHelp"].Value);
        }
        finally
        {
            CultureInfo.CurrentCulture = culture;
            CultureInfo.CurrentUICulture = uiCulture;
        }
    }
}
