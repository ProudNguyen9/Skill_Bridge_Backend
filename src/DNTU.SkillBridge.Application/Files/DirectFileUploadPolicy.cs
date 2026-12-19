using System.Text;

namespace DNTU.SkillBridge.Application.Files;

/// <summary>
/// Allowlist, size limits, and magic-byte validation for direct file uploads and static file serving.
/// </summary>
public static class DirectFileUploadPolicy
{
    public const long MaxImageBytes = 10L * 1024 * 1024;
    public const long MaxDocumentBytes = 25L * 1024 * 1024;
    public const long MaxArchiveOrPresentationBytes = 50L * 1024 * 1024;

    private sealed record AllowedFileSpec(string MimeType, long MaxSizeBytes);

    private static readonly IReadOnlyDictionary<string, AllowedFileSpec> Specs =
        new Dictionary<string, AllowedFileSpec>(StringComparer.OrdinalIgnoreCase)
        {
            [".jpg"] = new("image/jpeg", MaxImageBytes),
            [".jpeg"] = new("image/jpeg", MaxImageBytes),
            [".png"] = new("image/png", MaxImageBytes),
            [".webp"] = new("image/webp", MaxImageBytes),
            [".gif"] = new("image/gif", MaxImageBytes),
            [".pdf"] = new("application/pdf", MaxArchiveOrPresentationBytes),
            [".docx"] = new("application/vnd.openxmlformats-officedocument.wordprocessingml.document", MaxArchiveOrPresentationBytes),
            [".xlsx"] = new("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", MaxDocumentBytes),
            [".pptx"] = new("application/vnd.openxmlformats-officedocument.presentationml.presentation", MaxArchiveOrPresentationBytes),
            [".zip"] = new("application/zip", MaxArchiveOrPresentationBytes),
            [".doc"] = new("application/msword", MaxDocumentBytes),
            [".xls"] = new("application/vnd.ms-excel", MaxDocumentBytes),
            [".ppt"] = new("application/vnd.ms-powerpoint", MaxDocumentBytes),
            [".txt"] = new("text/plain", MaxDocumentBytes),
            [".csv"] = new("text/csv", MaxDocumentBytes),
        };

    public static IReadOnlyDictionary<string, string> AllowedExtensionMimeMap { get; } =
        Specs.ToDictionary(pair => pair.Key, pair => pair.Value.MimeType, StringComparer.OrdinalIgnoreCase);

    public static bool TryGetMimeType(string? extension, out string mimeType)
    {
        if (!string.IsNullOrWhiteSpace(extension) && Specs.TryGetValue(extension, out var spec))
        {
            mimeType = spec.MimeType;
            return true;
        }

        mimeType = string.Empty;
        return false;
    }

    public static bool IsSafeInlineContentType(string? contentType) =>
        !string.IsNullOrWhiteSpace(contentType) &&
        (contentType.StartsWith("image/jpeg", StringComparison.OrdinalIgnoreCase) ||
         contentType.StartsWith("image/png", StringComparison.OrdinalIgnoreCase) ||
         contentType.StartsWith("image/webp", StringComparison.OrdinalIgnoreCase) ||
         contentType.StartsWith("image/gif", StringComparison.OrdinalIgnoreCase) ||
         contentType.StartsWith("application/pdf", StringComparison.OrdinalIgnoreCase));

    public static bool IsSafeStorageKey(string? storageKey)
    {
        if (string.IsNullOrWhiteSpace(storageKey) || storageKey.Length > 300)
        {
            return false;
        }

        if (storageKey.IndexOf('\0') >= 0 ||
            storageKey.Contains("..", StringComparison.Ordinal) ||
            storageKey.Contains(':') ||
            storageKey.Contains('\\') ||
            storageKey.StartsWith('/') ||
            Path.IsPathRooted(storageKey))
        {
            return false;
        }

        var segments = storageKey.Split('/', StringSplitOptions.RemoveEmptyEntries);
        return segments.Length > 0 && segments.All(segment => segment != "." && segment != "..");
    }

    public static bool TryValidateMetadata(
        string? fileName,
        string? storageKey,
        long sizeBytes,
        out string canonicalContentType,
        out string? errorMessage)
    {
        canonicalContentType = string.Empty;
        errorMessage = null;

        if (string.IsNullOrWhiteSpace(fileName) || fileName.Length > 255)
        {
            errorMessage = "Tên tệp không hợp lệ.";
            return false;
        }

        var extension = Path.GetExtension(fileName);
        if (string.IsNullOrWhiteSpace(extension) || !Specs.TryGetValue(extension, out var spec))
        {
            errorMessage = "Định dạng tệp không được hỗ trợ. Chỉ chấp nhận ảnh (JPG, PNG, WEBP, GIF) và tài liệu (PDF, DOC/DOCX, XLS/XLSX, PPT/PPTX, ZIP, TXT, CSV).";
            return false;
        }

        if (sizeBytes <= 0 || sizeBytes > spec.MaxSizeBytes)
        {
            errorMessage = $"Dung lượng tệp vượt quá giới hạn tối đa {spec.MaxSizeBytes / (1024 * 1024)} MB cho định dạng {extension}.";
            return false;
        }

        if (!string.IsNullOrWhiteSpace(storageKey))
        {
            if (!IsSafeStorageKey(storageKey))
            {
                errorMessage = "Storage key không hợp lệ.";
                return false;
            }

            var keyExtension = Path.GetExtension(storageKey);
            if (!string.Equals(keyExtension, extension, StringComparison.OrdinalIgnoreCase))
            {
                errorMessage = "Phần mở rộng của customKey phải khớp với tệp tải lên.";
                return false;
            }
        }

        canonicalContentType = spec.MimeType;
        return true;
    }

    public static bool TryValidateSignature(string? extension, ReadOnlySpan<byte> headerBytes)
    {
        if (string.IsNullOrWhiteSpace(extension) || headerBytes.IsEmpty)
        {
            return false;
        }

        switch (extension.ToLowerInvariant())
        {
            case ".pdf":
                return headerBytes.Length >= 5 && headerBytes[..5].SequenceEqual("%PDF-"u8);

            case ".png":
                return headerBytes.Length >= 8 &&
                       headerBytes[..8].SequenceEqual(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A });

            case ".jpg":
            case ".jpeg":
                return headerBytes.Length >= 3 && headerBytes[..3].SequenceEqual(new byte[] { 0xFF, 0xD8, 0xFF });

            case ".webp":
                return headerBytes.Length >= 12 &&
                       headerBytes[..4].SequenceEqual("RIFF"u8) &&
                       headerBytes.Slice(8, 4).SequenceEqual("WEBP"u8);

            case ".gif":
                return headerBytes.Length >= 6 &&
                       (headerBytes[..6].SequenceEqual("GIF87a"u8) || headerBytes[..6].SequenceEqual("GIF89a"u8));

            case ".zip":
            case ".docx":
            case ".xlsx":
            case ".pptx":
                return headerBytes.Length >= 4 &&
                       (headerBytes[..4].SequenceEqual(new byte[] { 0x50, 0x4B, 0x03, 0x04 }) ||
                        headerBytes[..4].SequenceEqual(new byte[] { 0x50, 0x4B, 0x05, 0x06 }) ||
                        headerBytes[..4].SequenceEqual(new byte[] { 0x50, 0x4B, 0x07, 0x08 }));

            case ".doc":
            case ".xls":
            case ".ppt":
                return headerBytes.Length >= 8 &&
                       headerBytes[..8].SequenceEqual(new byte[] { 0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1 });

            case ".txt":
            case ".csv":
                return IsSafePlainText(headerBytes);

            default:
                return false;
        }
    }

    private static bool IsSafePlainText(ReadOnlySpan<byte> headerBytes)
    {
        if (headerBytes.IsEmpty || headerBytes.IndexOf((byte)0) >= 0)
        {
            return false;
        }

        // Strip UTF-8 BOM if present.
        var span = headerBytes.Length >= 3 && headerBytes[0] == 0xEF && headerBytes[1] == 0xBB && headerBytes[2] == 0xBF
            ? headerBytes[3..]
            : headerBytes;

        if (span.IsEmpty)
        {
            return false;
        }

        var text = Encoding.UTF8.GetString(span).TrimStart();
        if (text.Length == 0)
        {
            return false;
        }

        return !text.StartsWith("<!doctype", StringComparison.OrdinalIgnoreCase) &&
               !text.StartsWith("<html", StringComparison.OrdinalIgnoreCase) &&
               !text.StartsWith("<script", StringComparison.OrdinalIgnoreCase) &&
               !text.StartsWith("<svg", StringComparison.OrdinalIgnoreCase) &&
               !text.StartsWith("<?xml", StringComparison.OrdinalIgnoreCase);
    }
}
