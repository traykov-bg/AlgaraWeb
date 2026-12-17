using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Unicode;
using Algara.Data.Models;

namespace Algara.Web.Services.Checkout;

public static class OrderPartnerSnapshot
{
    private static readonly JsonSerializerOptions Options = new() { Encoder = JavaScriptEncoder.Create(UnicodeRanges.All) };

    public static string Create(Partner partner)
    {
        // CompanyN in older snapshots refers to the former Companies table and must never be
        // interpreted as the id of a partner. The order itself always belongs to the selected site.
        var company = partner.IsCompany ? partner : partner.Company;
        if (company?.N != partner.CompanyPartnerN || company is { IsCompany: false })
            throw new InvalidOperationException("The titular partner must be loaded when creating an order.");

        return JsonSerializer.Serialize(new
        {
            partner.Code, partner.SiteName, partner.Kind, partner.CompanyPartnerN,
            CompanyName = company?.SiteName, CountryCode = company?.CountryCode,
            RegistrationType = company?.RegistrationType, RegistrationNumber = company?.RegistrationNumber,
            VatNumber = company?.VatNumber, Version = Convert.ToBase64String(partner.RowVersion)
        }, Options);
    }
}
