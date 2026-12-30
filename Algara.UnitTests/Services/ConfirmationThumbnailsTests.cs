using Algara.Data.Models;
using Algara.Web.Services.Checkout;
using SkiaSharp;

namespace Algara.UnitTests.Services;

public sealed class ConfirmationThumbnailsTests
{
    [Fact]
    public void UsesTheSelectedPublicVariantOnlyWhileItMatchesTheSavedLine()
    {
        var item = new OrderItem { N = 14, ProductN = 3, ProductName = "Стол", VariantN = 8, VariantName = "Бял", Sku = "A8" };
        var variant = new ProductVariant
        {
            N = 8, ProductN = 3, Color = new() { Name = "Бял" }, Sku = "A8", ProductImageN = 42,
            Image = new() { N = 42, ProductN = 3, ImageUrl = "/uploads/products/white.jpg" }
        };
        var product = new Product
        {
            N = 3, Name = "Стол", OptionKind = ProductOptionKind.Color, ImageUrl = "/uploads/products/cover.jpg",
            Variants = [variant]
        };
        Assert.Equal(variant.Image.ImageUrl, ConfirmationThumbnails.Resolve(item, product));
        variant.Color.IsActive = false;
        Assert.Null(ConfirmationThumbnails.Resolve(item, product));
        variant.Color.IsActive = true;
        item.VariantName = "Сив";
        Assert.Null(ConfirmationThumbnails.Resolve(item, product));
        item.VariantName = "Бял";
        item.VariantN = null;
        Assert.Null(ConfirmationThumbnails.Resolve(item, product));
    }

    [Fact]
    public void AvoidsChangedPrivateAndCustomProducts()
    {
        var product = new Product { N = 3, Name = "Маса", Sku = "A3", ImageUrl = "/uploads/products/table.jpg" };
        var item = new OrderItem { N = 14, ProductN = 3, ProductName = "Маса", Sku = "A3" };
        Assert.Equal(product.ImageUrl, ConfirmationThumbnails.Resolve(item, product));
        product.IsStaffOnly = true;
        Assert.Null(ConfirmationThumbnails.Resolve(item, product));
        product.IsStaffOnly = false;
        item.IndividualManufacture = true;
        Assert.Null(ConfirmationThumbnails.Resolve(item, product));
        item.IndividualManufacture = false;
        item.Sku = "A4";
        Assert.Null(ConfirmationThumbnails.Resolve(item, product));
        item.Sku = "A3";
        product.Name = "Друг модел";
        Assert.Null(ConfirmationThumbnails.Resolve(item, product));
    }

    [Theory]
    [InlineData("uploads", "products", "N")]
    [InlineData("images", "uploads", "D")]
    public async Task ReencodesOnlyApprovedLocalUploadsAndHandlesMissingOrUnreadableFiles(
        string folder, string subfolder, string format)
    {
        var root = Directory.CreateTempSubdirectory("Algara.Thumbnails.");
        var directory = root.CreateSubdirectory(folder);
        var photos = directory.CreateSubdirectory(subfolder);
        var name = Guid.NewGuid().ToString(format) + ".png";
        var path = Path.Combine(photos.FullName, name);
        var url = $"/{folder}/{subfolder}/{name}";
        Task<byte[]?> Load(string value) => ConfirmationThumbnails.ReadAsync(root.FullName, value, default);
        try
        {
            Assert.Null(await Load(url));
            await File.WriteAllBytesAsync(path, [1, 2, 3]);
            Assert.Null(await Load(url));
            using var bitmap = new SKBitmap(400, 100);
            bitmap.Erase(SKColors.Transparent);
            using var source = SKImage.FromBitmap(bitmap);
            using var png = source.Encode(SKEncodedImageFormat.Png, 90);
            await File.WriteAllBytesAsync(path, png.ToArray());
            Assert.Null(await Load("https://example.test" + url));
            Assert.Null(await Load($"/{folder}/{subfolder}/../{subfolder}/{name}"));
            Assert.Null(await Load(url + "?download"));
            var jpeg = Assert.IsType<byte[]>(await Load(url));
            using var bytes = SKData.CreateCopy(jpeg);
            using var codec = SKCodec.Create(bytes);
            Assert.Equal(SKEncodedImageFormat.Jpeg, codec.EncodedFormat);
            Assert.Equal(200, codec.Info.Width);
            Assert.Equal(50, codec.Info.Height);
            using var restored = SKBitmap.Decode(jpeg);
            Assert.Equal(SKColors.White, restored.GetPixel(0, 0));
        }
        finally
        {
            File.Delete(path);
            photos.Delete();
            directory.Delete();
            root.Delete();
        }
    }
}
