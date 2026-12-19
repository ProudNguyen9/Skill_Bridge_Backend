using System.Text.RegularExpressions;
using DNTU.SkillBridge.Application.AiAssistant.Abstractions;
using DNTU.SkillBridge.Application.Files;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Logging;

namespace DNTU.SkillBridge.Infrastructure.AiAssistant;

public sealed partial class AiAttachmentReader(
    IWebHostEnvironment environment,
    IFileStorage fileStorage,
    IHttpClientFactory httpClientFactory,
    ILogger<AiAttachmentReader>? logger = null) : IAiAttachmentReader
{
    private const long MaxAttachmentBytes = 8 * 1024 * 1024;

    public static bool TryNormalizeSafeKey(string? storageKey, out string normalizedKey)
    {
        normalizedKey = string.Empty;
        if (string.IsNullOrWhiteSpace(storageKey) || storageKey.Length > 260)
        {
            return false;
        }

        var clean = storageKey.Trim().TrimStart('/').Replace('\\', '/');
        if (clean.StartsWith("uploads/", StringComparison.OrdinalIgnoreCase))
        {
            clean = clean["uploads/".Length..];
        }

        if (!clean.StartsWith("ai-attachments/", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (clean.Contains("..", StringComparison.Ordinal) ||
            clean.Contains(':', StringComparison.Ordinal) ||
            !SafeKeyRegex().IsMatch(clean))
        {
            return false;
        }

        normalizedKey = clean;
        return true;
    }

    public async Task<string?> ReadBase64Async(string storageKey, CancellationToken cancellationToken)
    {
        if (!TryNormalizeSafeKey(storageKey, out var cleanKey))
        {
            return null;
        }

        var localCandidates = new[]
        {
            Path.Combine(environment.WebRootPath ?? Path.Combine(Directory.GetCurrentDirectory(), "wwwroot"), "uploads", cleanKey),
            Path.Combine(Directory.GetCurrentDirectory(), "wwwroot", "uploads", cleanKey),
            Path.Combine(AppContext.BaseDirectory, "wwwroot", "uploads", cleanKey),
        };

        foreach (var path in localCandidates.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (File.Exists(path))
            {
                var info = new FileInfo(path);
                if (info.Length <= 0 || info.Length > MaxAttachmentBytes)
                {
                    return null;
                }

                var bytes = await File.ReadAllBytesAsync(path, cancellationToken);
                return Convert.ToBase64String(bytes);
            }
        }

        // Fallback safely only for non-local storage providers via IFileStorage signed URL
        try
        {
            var downloadUri = await fileStorage.CreateDownloadUrlAsync(cleanKey, TimeSpan.FromMinutes(2), cancellationToken);
            if (!downloadUri.IsAbsoluteUri || (downloadUri.Scheme != Uri.UriSchemeHttps && downloadUri.Scheme != Uri.UriSchemeHttp))
            {
                return null;
            }

            // Avoid SSRF loop back onto local self unless needed; remote bucket URLs download safely
            using var client = httpClientFactory.CreateClient(MultiProviderLlmGateway.HttpClientName);
            client.Timeout = TimeSpan.FromSeconds(15);
            using var response = await client.GetAsync(downloadUri, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            if (response.Content.Headers.ContentLength is > MaxAttachmentBytes)
            {
                return null;
            }

            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var ms = new MemoryStream();
            var buffer = new byte[81920];
            int read;
            while ((read = await stream.ReadAsync(buffer, cancellationToken)) > 0)
            {
                if (ms.Length + read > MaxAttachmentBytes) return null;
                ms.Write(buffer, 0, read);
            }
            return Convert.ToBase64String(ms.ToArray());
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger?.LogWarning(ex, "Failed to read AI attachment bytes from storage key {StorageKey}.", cleanKey);
            return null;
        }
    }

    [GeneratedRegex(@"^ai-attachments/[a-zA-Z0-9_\-/\.]+$")]
    private static partial Regex SafeKeyRegex();
}
