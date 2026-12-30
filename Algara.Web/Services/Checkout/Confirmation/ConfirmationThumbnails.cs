using Algara.Data.Data;
using Algara.Data.Models;
using SkiaSharp;

namespace Algara.Web.Services.Checkout;

internal static class ConfirmationThumbnails
{
    private const int LongEdge = 200;
    private const int MaxTotalBytes = 1_000_000;

    internal static async Task<IReadOnlyDictionary<int, byte[]>> LoadAsync(ShopDbContext db, Order order,
        IWebHostEnvironment? environment, CancellationToken ct)
    {
        var pictures = new Dictionary<int, byte[]>();
        var root = environment?.WebRootPath;
        if (string.IsNullOrWhiteSpace(root) || order.SubmissionId == null) return pictures;
        var items = order.OrderItems.Where(i => !i.IsService && !i.IndividualManufacture && i.N > 0)
            .OrderBy(i => i.N).Take(20).ToArray();
        if (items.Length == 0) return pictures;
        var products = await PublicProductImages.LoadAsync(db, items.Select(i => i.ProductN).Distinct().ToArray(),
            items.Where(i => i.VariantN.HasValue).Select(i => i.VariantN!.Value).Distinct().ToArray(), ct);
        var budget = MaxTotalBytes;
        foreach (var item in items)
        {
            ct.ThrowIfCancellationRequested();
            if (!products.TryGetValue(item.ProductN, out var product) || Resolve(item, product) is not { } url)
                continue;
            var jpeg = await ReadAsync(root, url, ct);
            if (jpeg == null || jpeg.Length > budget) continue;
            pictures[item.N] = jpeg;
            budget -= jpeg.Length;
        }
        return pictures;
    }

    // Illustrate only unchanged catalogue items. The order itself remains authoritative.
    internal static string? Resolve(OrderItem item, Product product)
    {
        if (item.IsService || item.IndividualManufacture || product.OrderMode == ProductOrderMode.InquiryOnly ||
            product.N != item.ProductN || product.Name != item.ProductName || string.IsNullOrWhiteSpace(item.Sku))
            return null;
        ProductVariant? variant = null;
        if (item.VariantN.HasValue)
        {
            variant = product.Variants.FirstOrDefault(v => v.N == item.VariantN && product.IsSelectableVariant(v));
            if (variant == null) return null;
            var color = variant.Color;
            var label = color.Fabric is { } fabric ? fabric.Name + " / " + color.Name : color.Name;
            if (label != item.VariantName) return null;
        }
        else if (product.OptionKind != ProductOptionKind.None || !string.IsNullOrEmpty(item.VariantName))
            return null;
        return item.Sku == (variant?.Sku ?? product.Sku)
            ? PublicProductImages.Resolve(product, variant, PathString.Empty) : null;
    }

    // Both current and legacy product uploads have a GUID filename. No URL or user-selected path is opened.
    internal static async Task<byte[]?> ReadAsync(string root, string url, CancellationToken ct)
    {
        if (url.Split('/') is not ["", var folder, var subfolder, var name] ||
            (folder, subfolder) is not (("uploads", "products") or ("images", "uploads"))) return null;
        var dot = name.LastIndexOf('.');
        if (dot is not (32 or 36) || !Guid.TryParseExact(name[..dot], dot == 32 ? "N" : "D", out _) ||
            name[dot..].ToLowerInvariant() is not (".jpg" or ".jpeg" or ".png" or ".webp")) return null;
        try
        {
            var directory = Path.Combine(root, folder);
            var parent = Path.Combine(directory, subfolder);
            var path = Path.Combine(parent, name);
            if (((File.GetAttributes(root) | File.GetAttributes(directory) | File.GetAttributes(parent) |
                 File.GetAttributes(path)) & FileAttributes.ReparsePoint) != 0) return null;
            await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
                8192, FileOptions.Asynchronous | FileOptions.SequentialScan);
            var length = file.Length;
            if (length is <= 0 or > ProductImageStorage.MaxImageBytes) return null;
            var bytes = new byte[(int)length];
            await file.ReadExactlyAsync(bytes, ct);
            ct.ThrowIfCancellationRequested();
            return Thumbnail(bytes);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or
            InvalidOperationException or NotSupportedException or DllNotFoundException or TypeInitializationException)
        {
            return null; // An optional photo must not prevent order confirmation.
        }
    }

    private static byte[]? Thumbnail(byte[] bytes)
    {
        using var data = SKData.CreateCopy(bytes);
        using var codec = SKCodec.Create(data);
        if (codec == null || codec.EncodedFormat is not (SKEncodedImageFormat.Jpeg or SKEncodedImageFormat.Png
            or SKEncodedImageFormat.Webp) || codec.EncodedOrigin != SKEncodedOrigin.TopLeft) return null;
        var size = codec.Info;
        if (size.Width is <= 0 or > ProductImageStorage.MaxDimension ||
            size.Height is <= 0 or > ProductImageStorage.MaxDimension ||
            (long)size.Width * size.Height > ProductImageStorage.MaxPixels || codec.FrameCount > 1) return null;
        var scale = Math.Min(1f, (float)LongEdge / Math.Max(size.Width, size.Height));
        var decode = codec.GetScaledDimensions(scale);
        if (decode.Width <= 0 || decode.Height <= 0 || (long)decode.Width * decode.Height > 4_000_000) return null;
        var info = new SKImageInfo(decode.Width, decode.Height, SKColorType.Rgba8888, SKAlphaType.Premul);
        using var source = new SKBitmap(info);
        if (codec.GetPixels(info, source.GetPixels()) != SKCodecResult.Success) return null;
        var width = Math.Max(1, (int)Math.Round(size.Width * scale));
        var height = Math.Max(1, (int)Math.Round(size.Height * scale));
        using var bitmap = new SKBitmap(width, height, SKColorType.Rgba8888, SKAlphaType.Opaque);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.White);
        canvas.DrawBitmap(source, new SKRect(0, 0, width, height), new SKSamplingOptions(SKFilterMode.Linear));
        using var image = SKImage.FromBitmap(bitmap);
        using var encoded = image.Encode(SKEncodedImageFormat.Jpeg, 82);
        return encoded?.ToArray();
    }
}
