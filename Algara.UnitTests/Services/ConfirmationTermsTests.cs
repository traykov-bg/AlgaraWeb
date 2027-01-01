using System.Net;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Algara.Data.Models;
using Algara.Identity.Data;
using Algara.Web.Services.Checkout;

namespace Algara.UnitTests.Services;

public sealed class ConfirmationTermsTests
{
    private static Order Accepted(string revision) => new()
    {
        TermsAcceptedAtUtc = DateTime.UnixEpoch,
        DeliverySnapshot = JsonSerializer.Serialize(new { TermsPolicyVersion = revision })
    };

    [Theory]
    [InlineData(null)]
    [InlineData("{")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("""{"TermsPolicyVersion":2.4}""")]
    [InlineData("""{"TermsPolicyVersion":"1.0"}""")]
    [InlineData("""{"TermsPolicyVersion":"99.0"}""")]
    [InlineData("""{"PrivacyPolicyVersion":"2.3"}""")]
    public void DoesNotSubstituteCurrentTermsForUnknownRevision(string? json)
    {
        var order = new Order { TermsAcceptedAtUtc = DateTime.UnixEpoch, DeliverySnapshot = json };
        Assert.Null(ConfirmationTerms.For(order));
    }

    [Fact]
    public void VersionAloneDoesNotEstablishAcceptance()
    {
        var order = Accepted(PolicyVersions.Terms);
        order.TermsAcceptedAtUtc = null;
        Assert.Null(ConfirmationTerms.For(order));
    }

    // Digests of the approved paragraph text, block types and headings in each historical copy.
    [Theory]
    [InlineData("2.0", "316C3181BB10A258546C3DAC672F5799A66DEB31E5378B1AC2A101BF8F3486CF")]
    [InlineData("2.1", "2A1F80F96CF85068B5FB4C14FFC9D6DA56D814209DB28C3E97EFAE4C43564A26")]
    [InlineData("2.2", "081D8B95C669920D21E96CDC5967062BFB9F17C6233B92A15CD0B6B2843B330A")]
    [InlineData("2.3", "35A53A624D9048146495D5DDCDABDB724CE4958C8FF2E2DD9D996697C882BCAA")]
    [InlineData("2.4", "FD3D62D558C2415533049FA9791EDC62E7995DD24077A0BD500FFA31C8EA9A08")]
    public void PreservesSpecificAcceptedTextAcrossRevisions(string revision, string digest)
    {
        var terms = Assert.IsType<ConfirmationTerms>(ConfirmationTerms.For(Accepted(revision)));
        Assert.Equal(new DateOnly(2026, 12, 30), terms.Date);
        Assert.Equal(Enumerable.Range(0, 15), terms.Sections.Select(section => section.Number));
        var lines = new List<string>();
        foreach (var section in terms.Sections)
        {
            if (section.Number != 0) lines.Add("title " + section.Title);
            lines.AddRange(section.Blocks.Select(block => block.Kind + " " + block.Text));
        }
        var text = string.Join('\n', lines);
        Assert.Equal(digest, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))));
    }

    [Fact]
    public void LatestArchiveMatchesTheBulgarianTermsShownAtCheckout()
    {
        var terms = Assert.IsType<ConfirmationTerms>(ConfirmationTerms.For(Accepted(PolicyVersions.Terms)));
        Assert.Equal(PolicyVersions.TermsDate, terms.Date);
        var page = ReadHomeView("Terms.cshtml");
        var titles = Regex.Matches(page, @"\(""\w+"", ""([^""]+)"", """).Select(m => m.Groups[1].Value);
        Assert.Equal(terms.Sections.Skip(1).Select(s => s.Title), titles);

        // Only the Bulgarian legal text is versioned. The ordering guide changes independently.
        page = Regex.Replace(page, @"@section OrderGuide .*?\}", "", RegexOptions.Singleline);
        var merchant = Regex.Replace(ReadHomeView("_LegalMerchant.cshtml"),
            @"@\(english \? ""[^""]*"" : ""([^""]*)""\)", "$1");
        merchant = Regex.Replace(merchant, @"@if [^{]+\{|\}", "")
            .Replace("@contact.PublicEmail", "info@algara.bg").Replace("@contact.Phone", "089 542 7262");
        page = page.Replace("<partial name=\"_LegalMerchant\" />", merchant);
        page = page.Replace("<li class=\"ixReturnPrice\">@price</li>",
            string.Join("", Algara.Web.Services.Shipping.ReturnTransportZones.Terms25(null).Select(p => $"<li>{p}</li>")));

        var blocks = Regex.Matches(page, @"<(p|li|blockquote)>(.*?)</\1>", RegexOptions.Singleline)
            .Select(m => new ConfirmationBlock(m.Groups[1].Value, string.Join('\n',
                Regex.Split(m.Groups[2].Value, @"<br\s*/?>").Select(line =>
                    Regex.Replace(WebUtility.HtmlDecode(Regex.Replace(line, "<[^>]+>", "")), @"\s+", " ").Trim()))));
        Assert.Equal(terms.Sections.SelectMany(s => s.Blocks), blocks);
    }

    private static string ReadHomeView(string file, [CallerFilePath] string source = "") =>
        File.ReadAllText(Path.Combine(Path.GetDirectoryName(source)!, "..", "..", "Algara.Web", "Views", "Home", file));
}
