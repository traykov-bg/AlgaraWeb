using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Unicode;
using Algara.Data.Models;

namespace Algara.Web.Services.Checkout;

internal static class OrderPartnerSnapshot
{
    private static readonly JsonSerializerOptions Options = new() { Encoder = JavaScriptEncoder.Create(UnicodeRanges.All) };

    public static string Create(Partner partner) => JsonSerializer.Serialize(new
    {
        partner.Code, partner.SiteName, partner.Kind, partner.CompanyN,
        CompanyName = partner.Company?.Name, LegalForm = partner.Company?.LegalForm,
        RegistrationNumber = partner.Company?.RegistrationNumber, VatNumber = partner.Company?.VatNumber,
        Version = Convert.ToBase64String(partner.RowVersion)
    }, Options);
}
