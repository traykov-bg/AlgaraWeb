using System.Globalization;
using System.Xml.Linq;
using Algara.Data.Models;
using Algara.Identity.Data;
using Algara.Identity.Models;
using Algara.Web.Services.Shipping;
using Microsoft.EntityFrameworkCore;

namespace Algara.Web.Services.Checkout;

internal sealed record ConfirmationBlock(string Kind, string Text);
internal sealed record ConfirmationSection(int Number, string Title, IReadOnlyList<ConfirmationBlock> Blocks);

internal sealed record ConfirmationTerms(DateOnly Date, IReadOnlyList<ConfirmationSection> Sections)
{
    private static readonly IReadOnlyDictionary<string, ConfirmationTerms> Archive = LoadArchive();

    private static (string Edition, int TariffId)? Accepted(Order order)
    {
        if (order.TermsAcceptedAtUtc is null) return null;
        var value = OrderSnapshotJson.Read(order.DeliverySnapshot).Text("TermsPolicyVersion");
        if (value is null) return null;
        if (Archive.ContainsKey(value)) return (value, 0);
        if (!Version.TryParse(value, out var version) || version.ToString() != value ||
            version.Revision != -1 || version.Build <= 0 || version.ToString(2) != "2.5") return null;
        return ("2.5", version.Build);
    }

    internal static async Task<ReturnTransportTariff?> LoadTariffAsync(IdentityDbContext identity, Order order, CancellationToken ct)
    {
        if (Accepted(order) is not { TariffId: > 0 } accepted) return null;
        return await identity.Set<ReturnTransportTariff>().AsNoTracking()
            .SingleAsync(t => t.Id == accepted.TariffId, ct);
    }

    public static ConfirmationTerms? For(Order order, ReturnTransportTariff? returnTariff = null)
    {
        // An unknown revision must never inherit the prices in force at confirmation.
        if (Accepted(order) is not { } accepted) return null;
        var edition = Archive[accepted.Edition];
        if (accepted.Edition != "2.5") return edition;
        if (accepted.TariffId != (returnTariff?.Id ?? 0)) return null;
        var prices = ReturnTransportZones.Terms25(returnTariff).Select(t => new ConfirmationBlock("li", t));
        return edition with
        {
            Sections = edition.Sections.Select(section => section.Number != 7 ? section : section with
            {
                Blocks = section.Blocks.SelectMany(b => b.Kind == "returnTransport" ? prices : new[] { b }).ToArray()
            }).ToArray()
        };
    }

    private static Dictionary<string, ConfirmationTerms> LoadArchive()
    {
        using var stream = typeof(ConfirmationTerms).Assembly.GetManifestResourceStream(
            typeof(ConfirmationTerms), "Confirmation.Terms.Bulgarian.xml")
            ?? throw new InvalidOperationException("The Bulgarian terms archive is missing.");
        var result = new Dictionary<string, ConfirmationTerms>(StringComparer.Ordinal);
        foreach (var edition in XDocument.Load(stream).Root!.Elements("edition"))
        {
            var date = DateOnly.ParseExact(edition.Attribute("date")!.Value, "yyyy-MM-dd", CultureInfo.InvariantCulture);
            foreach (var version in edition.Attribute("versions")!.Value.Split(' '))
            {
                var sections = edition.Elements("section").Select(section =>
                {
                    var number = (int)section.Attribute("number")!;
                    var blocks = section.Elements().Where(e => e.Attribute("versions") is not { } versions ||
                        versions.Value.Split(' ').Contains(version)).ToArray();
                    var title = number == 0 ? "" : blocks.Single(e => e.Name == "title").Value;
                    return new ConfirmationSection(number, title, blocks.Where(e => e.Name != "title")
                        .Select(e => new ConfirmationBlock(e.Name.LocalName, e.Value)).ToArray());
                }).ToArray();
                result.Add(version, new ConfirmationTerms(date, sections));
            }
        }
        return result;
    }
}
