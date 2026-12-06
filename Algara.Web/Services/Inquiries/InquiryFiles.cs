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
}
