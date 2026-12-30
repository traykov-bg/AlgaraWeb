using System.Globalization;
using System.Xml.Linq;
using Algara.Data.Models;

namespace Algara.Web.Services.Checkout;

internal sealed record ConfirmationBlock(string Kind, string Text);
internal sealed record ConfirmationSection(int Number, string Title, IReadOnlyList<ConfirmationBlock> Blocks);

internal sealed record ConfirmationTerms(DateOnly Date, IReadOnlyList<ConfirmationSection> Sections)
{
    private static readonly IReadOnlyDictionary<string, ConfirmationTerms> Archive = LoadArchive();

    public static ConfirmationTerms? For(Order order)
    {
        // A missing acceptance or an ambiguous historical revision (notably 1.0)
        // never authorizes substituting the terms in effect on the confirmation date.
        if (order.TermsAcceptedAtUtc is null) return null;
        var version = OrderSnapshotJson.Read(order.DeliverySnapshot).Text("TermsPolicyVersion");
        return version is null ? null : Archive.GetValueOrDefault(version);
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
