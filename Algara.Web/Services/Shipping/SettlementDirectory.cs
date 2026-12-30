using Algara.Identity.Data;
using Microsoft.EntityFrameworkCore;
using PlaceRow = Algara.Identity.Models.Settlement;

namespace Algara.Web.Services.Shipping;

public sealed record Settlement(string Code, string Type, string Name, string Municipality, string Region, string LatinName)
{
    public string Label => $"{Type} {Name}, общ. {Municipality}, обл. {Region}";
    // EKATTE identifies a locality, not a postal district.
    public string? PostalCode => null;
}

public interface ISettlementLookup
{
    Task<SettlementMatch?> LookupAsync(string? code, CancellationToken ct = default);
}

public interface ISettlementDirectory : ISettlementLookup
{
    Task<IReadOnlyList<Settlement>> SearchAsync(string? term, CancellationToken ct = default);
    Task<IReadOnlyList<string>> RegionsAsync(CancellationToken ct = default);
    Task<(IReadOnlyList<string> Municipalities, IReadOnlyList<Settlement> Places)> BrowseAsync(
        string? region, string? municipality, string? term, CancellationToken ct = default);
    Task<IReadOnlyDictionary<string, Settlement>> FindManyAsync(IEnumerable<string> codes, CancellationToken ct = default);
}

public sealed class SettlementDirectory(IdentityDbContext db) : ISettlementDirectory
{
    private static readonly string[] Suggested = ["56784", "68134", "10135", "07079", "68850", "63427"];
    private IQueryable<PlaceRow> Places => db.Settlements.AsNoTracking();
    private static bool IsCode(string? code) => code is { Length: 5 } && code.All(char.IsAsciiDigit);

    private static IQueryable<Settlement> Project(IQueryable<PlaceRow> rows) =>
        rows.Select(p => new Settlement(p.Code, p.Type, p.Name, p.Municipality, p.Region, p.LatinName));

    public async Task<SettlementMatch?> LookupAsync(string? code, CancellationToken ct = default)
    {
        if (!IsCode(code)) return null;
        // Only the selected row and its homonyms can affect the carrier's office match.
        var selected = Places.Where(p => p.Code == code);
        var names = await Project(Places.Where(p => selected.Any(s => s.Name == p.Name || s.LatinName == p.LatinName)))
            .ToListAsync(ct);
        var place = names.SingleOrDefault(p => p.Code == code);
        return place == null ? null : new(place, names);
    }

    public async Task<IReadOnlyDictionary<string, Settlement>> FindManyAsync(IEnumerable<string> codes, CancellationToken ct = default)
    {
        var result = new Dictionary<string, Settlement>(StringComparer.Ordinal);
        // Keep even a country-wide selection below the SQL Server parameter limit.
        foreach (var batch in codes.Where(IsCode).Distinct(StringComparer.Ordinal).Chunk(1000))
        {
            foreach (var p in await Project(Places.Where(s => batch.Contains(s.Code))).ToListAsync(ct))
                result.Add(p.Code, p);
        }
        return result;
    }

    public async Task<IReadOnlyList<Settlement>> SearchAsync(string? term, CancellationToken ct = default)
    {
        if (term is { Length: > 120 }) return [];
        if (string.IsNullOrWhiteSpace(term))
        {
            var places = await FindManyAsync(Suggested, ct);
            return Suggested.Where(places.ContainsKey).Select(c => places[c]).ToArray();
        }
        return await Project(Filter(Places, term.Trim()).Take(20)).ToListAsync(ct);
    }

    public async Task<IReadOnlyList<string>> RegionsAsync(CancellationToken ct = default) =>
        await Places.Select(p => p.Region).Distinct().OrderBy(r => r).ToListAsync(ct);

    public async Task<(IReadOnlyList<string> Municipalities, IReadOnlyList<Settlement> Places)> BrowseAsync(
        string? region, string? municipality, string? term, CancellationToken ct = default)
    {
        region = region?.Trim();
        municipality = municipality?.Trim();
        term = term?.Trim();
        var rows = Places;
        IReadOnlyList<string> municipalities = [];
        if (!string.IsNullOrEmpty(region))
        {
            rows = rows.Where(p => p.Region == region);
            municipalities = await rows.Select(p => p.Municipality).Distinct().OrderBy(m => m).ToListAsync(ct);
        }
        if (!string.IsNullOrEmpty(municipality))
        {
            if (string.IsNullOrEmpty(region)) return (municipalities, []);
            rows = rows.Where(p => p.Municipality == municipality);
        }
        else if (term is not { Length: >= 2 }) return (municipalities, []);
        if (term is { Length: > 120 }) return (municipalities, []);
        if (!string.IsNullOrEmpty(term)) rows = Filter(rows, term);
        return (municipalities, await Project(rows.OrderBy(p => p.Name).ThenBy(p => p.Municipality).ThenBy(p => p.Code))
            .ToListAsync(ct));
    }

    // Case-insensitive matching is provided by the Cyrillic collation of the directory columns.
    private static IQueryable<PlaceRow> Filter(IQueryable<PlaceRow> rows, string query)
    {
        if (query.All(char.IsAsciiDigit))
            return rows.Where(p => p.Code.StartsWith(query)).OrderBy(p => p.Code);
        var type = StripType(ref query);
        var words = query.Split([' ', ',', '.'], StringSplitOptions.RemoveEmptyEntries)
            .Where(w => !Equal(w, "общ") && !Equal(w, "обл")).ToArray();
        if (words.Length == 0) return rows.Where(p => false).OrderBy(p => p.Code);
        if (type != null) rows = rows.Where(p => p.Type == type);
        var first = words[0];
        rows = rows.Where(p => p.Name.StartsWith(first) || p.LatinName.StartsWith(first));
        foreach (var word in words.Skip(1))
            rows = rows.Where(p => p.Name.Contains(word) || p.LatinName.Contains(word) ||
                p.Municipality.Contains(word) || p.Region.Contains(word));
        return rows.OrderByDescending(p => p.Name == query || p.LatinName == query)
            .ThenByDescending(p => p.Type == "гр.").ThenBy(p => p.Code);
    }

    internal static string? StripType(ref string text)
    {
        foreach (var prefix in new[] { "гр.", "с.", "ман.", "град ", "село " })
        {
            if (!text.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
            text = text[prefix.Length..].TrimStart();
            return prefix switch { "град " => "гр.", "село " => "с.", _ => prefix };
        }
        return null;
    }

    internal static bool Equal(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}

// Resolve ambiguity once per destination, not once for every office returned by a courier.
public sealed class SettlementMatch(Settlement place, IReadOnlyList<Settlement> homonyms)
{
    public Settlement Place => place;

    public bool MatchesOffice(string name, string? type = null, string? municipality = null, string? region = null)
    {
        name = name.Trim();
        var prefix = SettlementDirectory.StripType(ref name);
        var local = SettlementDirectory.Equal(name, place.Name);
        if (!local && !SettlementDirectory.Equal(name, place.LatinName)) return false;
        var candidates = homonyms.Where(s => SettlementDirectory.Equal(local ? s.Name : s.LatinName, name));
        if (!candidates.Skip(1).Any()) return true;
        var kind = prefix ?? (type?.Trim().TrimEnd('.').ToLowerInvariant() switch
        {
            "гр" or "град" or "town" or "city" => "гр.",
            "с" or "село" or "village" => "с.",
            _ => null
        });
        var matches = candidates.Where(s => (kind == null || s.Type == kind) &&
            (string.IsNullOrWhiteSpace(municipality) || SettlementDirectory.Equal(s.Municipality, municipality.Trim())) &&
            (string.IsNullOrWhiteSpace(region) || SettlementDirectory.Equal(s.Region, region.Trim()))).Take(2).ToArray();
        return matches.Length == 1 && matches[0].Code == place.Code;
    }
}
