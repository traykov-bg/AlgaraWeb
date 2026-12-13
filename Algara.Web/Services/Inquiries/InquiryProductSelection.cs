using Algara.Data.Models;
using System.Globalization;
using Algara.Web.ViewModels;
namespace Algara.Web.Services.Inquiries;
public static class InquiryProductSelection
{
    public static string? Describe(Product product, int? variantN, int quantity, string language)
        => Describe(product, variantN, quantity, language, out _);

    internal static string? Describe(Product product, int? variantN, int quantity, string language, out ProductVariant? variant)
    {
        variant = null;
        if (!product.IsActive || product.IsService || quantity is < 1 or > 99) return null;
        variant = product.GetSelectableVariants().SingleOrDefault(x => x.N == variantN);
        if (product.OptionKind == ProductOptionKind.None ? variantN != null : variant == null) return null;
        var en = language == "en";
        var parts = new List<string> { $"{product.GetName(language)} (#{product.N})", $"SKU: {variant?.Sku ?? product.Sku}" };
        if (variant != null)
        {
            parts.Add((en ? "Selection: " : "Избор: ") +
                (variant.Color.Fabric == null ? "" : variant.Color.Fabric.GetName(language) + " / ") + variant.Color.GetName(language) + $" (#{variant.N})");
        }
        parts.Add((en ? "Quantity: " : "Количество: ") + quantity.ToString(CultureInfo.InvariantCulture));
        return string.Join("\n", parts);
    }

    public static string Dimensions(Product product, string language)
    {
        var en = language == "en";
        var parts = new List<string>();
        if (product.WidthCm is { } width)
            parts.Add(en ? $"Width {width:0.##} cm" : $"Ширина {width:0.##} см");
        if (product.HeightCm is { } height)
            parts.Add(en ? $"Height {height:0.##} cm" : $"Височина {height:0.##} см");
        if (product.DepthCm is { } depth)
            parts.Add(en ? $"Depth {depth:0.##} cm" : $"Дълбочина {depth:0.##} см");
        return string.Join(", ", parts);
    }

    // Keep the original wording, SKU and option even if the catalogue has since changed.
    // Legacy or free-text descriptions are displayed intact unless the saved header matches.
    public static (string? Selection, string Message) SplitDescription(FurnitureInquiry inquiry)
    {
        var text = inquiry.Description;
        var end = text.IndexOf(InquiryForm.SelectionSeparator, StringComparison.Ordinal);
        if (end <= 0 || inquiry.ProductN == null || inquiry.Quantity is not (>= 1 and <= 99))
            return (null, text);

        var en = inquiry.Language == "en";
        var lines = text[..end].Split('\n');
        var quantity = (en ? "Quantity: " : "Количество: ") + inquiry.Quantity.Value.ToString(CultureInfo.InvariantCulture);
        if (lines.Length != (inquiry.VariantN.HasValue ? 4 : 3)
            || !lines[0].EndsWith($" (#{inquiry.ProductN})", StringComparison.Ordinal)
            || !lines[1].StartsWith("SKU: ", StringComparison.Ordinal) || string.IsNullOrWhiteSpace(lines[1][5..])
            || lines[^1] != quantity)
            return (null, text);

        if (inquiry.VariantN.HasValue &&
            (!lines[2].StartsWith(en ? "Selection: " : "Избор: ", StringComparison.Ordinal)
                || !lines[2].EndsWith($" (#{inquiry.VariantN})", StringComparison.Ordinal)))
            return (null, text);

        var message = text[(end + InquiryForm.SelectionSeparator.Length)..];
        return string.IsNullOrWhiteSpace(message) ? (null, text) : (text[..end], message);
    }
}
