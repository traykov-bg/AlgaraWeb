using System.Text;
using System.Text.RegularExpressions;

namespace Algara.Web.Services;

public sealed record PreparedPrivateDocument(byte[] Contents, string Extension);

/// <summary>Validates an image or PDF for private storage.</summary>
public static class PrivateDocumentUploads
{
    public const int MaxBytes = 5 * 1024 * 1024;

    public static async Task<PreparedPrivateDocument> PrepareAsync(IFormFile file, ProductImageStorage images, CancellationToken ct)
    {
        if (file.Length is <= 0 or > MaxBytes)
            throw new ProductImageValidationException("Files");

        if (!Path.GetExtension(file.FileName).Equals(".pdf", StringComparison.OrdinalIgnoreCase))
        {
            var prepared = (await images.PrepareAsync([file], ct))[0];
            return new PreparedPrivateDocument(prepared.Bytes, prepared.Extension);
        }

        var bytes = await ReadBytesAsync(file, ct);
        if (!LooksLikePdf(bytes)) throw new ProductImageValidationException("Files");
        return new PreparedPrivateDocument(bytes, ".pdf");
    }

    public static string? ContentType(string extension) => extension switch
    {
        ".pdf" => "application/pdf",
        ".jpg" => "image/jpeg",
        ".png" => "image/png",
        ".webp" => "image/webp",
        _ => null
    };

    public static async Task<PreparedPrivateDocument> PrepareOriginalAsync(IFormFile file, CancellationToken ct)
    {
        var extension = Path.GetExtension(file.FileName).ToLowerInvariant();
        if (extension == ".jpeg") extension = ".jpg";
        if (file.Length is <= 0 or > MaxBytes || ContentType(extension) is not { } expected ||
            !string.Equals(file.ContentType, expected, StringComparison.OrdinalIgnoreCase))
            throw new ProductImageValidationException("Files");

        var bytes = await ReadBytesAsync(file, ct);
        if (extension == ".pdf" ? !LooksLikePdf(bytes) : ProductImageStorage.OriginalExtension(bytes, ct) != extension)
            throw new ProductImageValidationException("Files");
        return new PreparedPrivateDocument(bytes, extension);
    }

    private static async Task<byte[]> ReadBytesAsync(IFormFile file, CancellationToken ct)
    {
        await using var input = file.OpenReadStream();
        using var output = new MemoryStream();
        var buffer = new byte[81920];
        int read;
        while ((read = await input.ReadAsync(buffer, ct)) > 0)
        {
            if (output.Length + read > MaxBytes) throw new ProductImageValidationException("Files");
            output.Write(buffer, 0, read);
        }

        return output.ToArray();
    }

    public static bool LooksLikePdf(byte[] bytes)
    {
        if (bytes.Length < 32 || bytes.Length > MaxBytes) return false;
        var header = Encoding.ASCII.GetString(bytes, 0, 8);
        var tail = Encoding.ASCII.GetString(bytes, Math.Max(0, bytes.Length - 1024), Math.Min(1024, bytes.Length)).TrimEnd();
        if (!(header.StartsWith("%PDF-1.", StringComparison.Ordinal) && header[7] is >= '0' and <= '7') && header != "%PDF-2.0") return false;
        var end = Regex.Match(tail, @"startxref\s+([0-9]+)\s+%%EOF$", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
        if (!end.Success || !int.TryParse(end.Groups[1].Value, out var offset) || offset < 8 || offset >= bytes.Length - 10) return false;
        var reference = Encoding.ASCII.GetString(bytes, offset, Math.Min(100, bytes.Length - offset));
        // Traditional cross-reference table or cross-reference stream object.
        return reference.StartsWith("xref", StringComparison.Ordinal) ||
            Regex.IsMatch(reference, @"^[0-9]+\s+[0-9]+\s+obj\b", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
    }
}
