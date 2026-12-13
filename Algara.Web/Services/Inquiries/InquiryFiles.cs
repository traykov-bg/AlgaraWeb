using Algara.Data.Models;

namespace Algara.Web.Services.Inquiries;

public sealed class InquiryFiles(ProductImageStorage images)
{
    public const int MaxFiles = 5, MaxBytes = PrivateDocumentUploads.MaxBytes;

    public async Task<List<InquiryAttachment>> PrepareAsync(IReadOnlyList<IFormFile> files, CancellationToken ct)
    {
        if (files.Count > MaxFiles) throw new ProductImageValidationException("Files");
        var result = new List<InquiryAttachment>();
        foreach (var file in files)
        {
            var prepared = await PrivateDocumentUploads.PrepareAsync(file, images, ct);
            var prefix = prepared.Extension == ".pdf" ? "sketch" : "photo";
            result.Add(new InquiryAttachment
            {
                Contents = prepared.Contents,
                FileName = $"{prefix}-{result.Count + 1}{prepared.Extension}"
            });
        }
        return result;
    }

    public static bool LooksLikePdf(byte[] bytes) => PrivateDocumentUploads.LooksLikePdf(bytes);

    // Stored names and extensions are generated after validation at upload. Avoid
    // rendering unknown legacy formats or files whose type disagrees with the name.
    public static string? PreviewContentType(InquiryAttachment file)
    {
        var bytes = file.Contents.AsSpan();
        return Path.GetExtension(file.FileName).ToLowerInvariant() switch
        {
            ".jpg" or ".jpeg" when bytes is [0xff, 0xd8, 0xff, ..] => "image/jpeg",
            ".png" when bytes is [0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a, ..] => "image/png",
            ".webp" when bytes.Length >= 12 && bytes.StartsWith("RIFF"u8) && bytes[8..].StartsWith("WEBP"u8) => "image/webp",
            ".pdf" when LooksLikePdf(file.Contents) => "application/pdf",
            _ => null
        };
    }
}
