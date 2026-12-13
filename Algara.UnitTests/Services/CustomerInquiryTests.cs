using Algara.Data.Models;
using Algara.Web.Services.Inquiries;
using Algara.Web.ViewModels;

namespace Algara.UnitTests.Services;

public sealed class CustomerInquiryTests
{
    [Theory]
    [InlineData(null, "7,6,5,4,3,2,1")]
    [InlineData("reply", "3")]
    [InlineData("waiting", "2,1")]
    [InlineData("history", "7,6,5,4")]
    [InlineData("unknown", "7,6,5,4,3,2,1")]
    public void FilterChangesRowsButCountsIncludeEveryGroup(string? filter, string expected)
    {
        var rows = Enum.GetValues<InquiryStatus>().Select((s, i) => new FurnitureInquiry { N = i + 1, Status = s }).ToList();
        var list = new CustomerInquiryList(rows.ToDictionary(q => q.Status, _ => 1), filter, 1);
        Assert.Equal(7, list.Total);
        Assert.Equal(1, list.ReplyCount);
        Assert.Equal(2, list.WaitingCount);
        Assert.Equal(4, list.HistoryCount);
        Assert.Equal(expected, string.Join(",", list.ApplyPage(rows.AsQueryable()).Select(q => q.N)));
        Assert.Equal(filter == "unknown" ? null : filter, list.Filter);
    }

    [Fact]
    public void PageIsClampedAfterFilteringAndNeverShowsAPhantomPage()
    {
        var rows = Enumerable.Range(1, 150).Select(i => new FurnitureInquiry
        {
            N = i, Status = i % 3 == 0 ? InquiryStatus.Offered : InquiryStatus.InProgress
        }).AsQueryable();
        var counts = rows.GroupBy(q => q.Status).ToDictionary(g => g.Key, g => g.Count());
        var list = new CustomerInquiryList(counts, "waiting", int.MaxValue);
        Assert.Equal(2, list.PageCount);
        Assert.Equal(2, list.Page);
        var page = list.ApplyPage(rows).ToList();
        Assert.Equal(50, page.Count);
        Assert.Equal(74, page.First().N);
        Assert.Equal(1, page.Last().N);
        Assert.All(page, q => Assert.Equal(InquiryStatus.InProgress, q.Status));
        var empty = new CustomerInquiryList(counts, "history", -1);
        Assert.Equal(1, empty.Page);
        Assert.Empty(empty.ApplyPage(rows));
    }

    [Theory]
    [InlineData("bg", false)]
    [InlineData("bg", true)]
    [InlineData("en", false)]
    [InlineData("en", true)]
    public void HistoricalSelectionIsDisplayedSeparatelyWithoutRebuildingFromTheLiveProduct(string language, bool option)
    {
        var product = new Product { N = 5, Name = "Стол", Sku = "CHAIR" };
        if (option)
        {
            product.OptionKind = ProductOptionKind.Color;
            product.Variants.Add(new ProductVariant
            {
                N = 8, ProductN = product.N, Sku = "CHAIR-8", Color = new CatalogColor { Name = "Blue" }
            });
        }
        var inquiry = new FurnitureInquiry { Language = language, ProductN = 5, VariantN = option ? 8 : null, Quantity = 3 };
        var selection = InquiryProductSelection.Describe(product, inquiry.VariantN, 3, language);
        const string body = "Original message\n\nSecond paragraph";
        inquiry.Description = selection + "\n\n" + body;
        var result = InquiryProductSelection.SplitDescription(inquiry);
        Assert.Equal(selection, result.Selection);
        Assert.Equal(body, result.Message);
    }

    [Theory]
    [InlineData("Customer text\n\nAnother paragraph")]
    [InlineData("Chair (#9)\nSKU: BLUE\nSelection: Blue (#8)\nQuantity: 3\n\nQuestion")]
    [InlineData("Chair (#5)\nSKU: BLUE\nSelection: Blue (#7)\nQuantity: 3\n\nQuestion")]
    [InlineData("Chair (#5)\nSKU: BLUE\nSelection: Blue (#8)\nQuantity: 2\n\nQuestion")]
    [InlineData("Chair (#5)\nCode: BLUE\nSelection: Blue (#8)\nQuantity: 3\n\nQuestion")]
    [InlineData("Chair (#5)\nSKU: BLUE\nSelection: Blue (#8)\nQuantity: 3\n\n")]
    public void UnrecognizedDescriptionsRemainIntact(string description)
    {
        var inquiry = new FurnitureInquiry { Language = "en", ProductN = 5, VariantN = 8, Quantity = 3, Description = description };
        var result = InquiryProductSelection.SplitDescription(inquiry);
        Assert.Null(result.Selection);
        Assert.Equal(description, result.Message);
    }

    [Fact]
    public void PreviewsMatchTheStoredFormatAndNeverTrustAnExtensionAlone()
    {
        static string? Preview(string name, byte[] bytes) =>
            InquiryFiles.PreviewContentType(new InquiryAttachment { FileName = name, Contents = bytes });
        var pdf = InquiryFileTests.Pdf();
        Assert.Equal("application/pdf", Preview("sketch-1.pdf", pdf));
        Assert.Equal("image/jpeg", Preview("photo-1.jpg", [0xff, 0xd8, 0xff, 0xe0]));
        Assert.Equal("image/png", Preview("photo-1.png", [0x89, 0x50, 0x4e, 0x47, 13, 10, 26, 10]));
        Assert.Equal("image/webp", Preview("photo-1.webp", "RIFF0000WEBP"u8.ToArray()));
        Assert.Null(Preview("other.html", pdf));
        Assert.Null(Preview("photo-1.png", pdf));
        Assert.Null(Preview("photo-1.webp", "RIFF0000WAVE"u8.ToArray()));
        Assert.Null(Preview("sketch-1.pdf", "<html>"u8.ToArray()));
    }
}
