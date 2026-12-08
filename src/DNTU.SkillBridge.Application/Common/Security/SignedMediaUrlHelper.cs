using System.Security.Cryptography;
using System.Text;
using DNTU.SkillBridge.Application.Common.Options;
using Microsoft.Extensions.Options;

namespace DNTU.SkillBridge.Application.Common.Security;

public interface ISignedMediaUrlService
{
    string CreateSignedViewUrl(
        string endpointPath,
        string purpose,
        string storageKey,
        TimeSpan? ttl = null,
        Guid? userId = null);

    string CreateSignedUploadUrl(
        string endpointPath,
        string purpose,
        string storageKey,
        TimeSpan? ttl = null,
        Guid? userId = null);

    bool Verify(
        string purpose,
        string storageKey,
        string? sig,
        long? exp,
        Guid? userId = null);
}

public sealed class SignedMediaUrlService(IOptions<JwtOptions> jwtOptions) : ISignedMediaUrlService
{
    private string SigningKey => jwtOptions.Value.SigningKey;

    public string CreateSignedViewUrl(
        string endpointPath,
        string purpose,
        string storageKey,
        TimeSpan? ttl = null,
        Guid? userId = null) =>
        SignedMediaUrlHelper.BuildSignedUrl(
            endpointPath,
            SigningKey,
            purpose,
            storageKey,
            ttl ?? TimeSpan.FromHours(24),
            userId);

    public string CreateSignedUploadUrl(
        string endpointPath,
        string purpose,
        string storageKey,
        TimeSpan? ttl = null,
        Guid? userId = null) =>
        SignedMediaUrlHelper.BuildSignedUrl(
            endpointPath,
            SigningKey,
            purpose,
            storageKey,
            ttl ?? TimeSpan.FromMinutes(15),
            userId);

    public bool Verify(
        string purpose,
        string storageKey,
        string? sig,
        long? exp,
        Guid? userId = null) =>
        SignedMediaUrlHelper.TryVerify(SigningKey, purpose, storageKey, sig, exp, userId);
}

public static class SignedMediaUrlHelper
{
    public const string PurposeChatView = "chat-view";
    public const string PurposeChatUpload = "chat-upload";
    public const string PurposeAiView = "ai-view";

    public static string NormalizeStorageKey(string? rawKey)
    {
        if (string.IsNullOrWhiteSpace(rawKey))
        {
            return string.Empty;
        }

        var clean = rawKey.Trim().Replace('\\', '/').TrimStart('/');
        if (clean.StartsWith("uploads/", StringComparison.OrdinalIgnoreCase))
        {
            clean = clean["uploads/".Length..];
        }

        return clean;
    }

    public static bool IsPrivateMediaKey(string? rawKey)
    {
        var normalized = NormalizeStorageKey(rawKey);
        return normalized.StartsWith("chat/", StringComparison.OrdinalIgnoreCase)
            || string.Equals(normalized, "chat", StringComparison.OrdinalIgnoreCase)
            || normalized.StartsWith("ai-attachments/", StringComparison.OrdinalIgnoreCase)
            || string.Equals(normalized, "ai-attachments", StringComparison.OrdinalIgnoreCase);
    }

    public static string Sign(
        string signingKey,
        string purpose,
        string storageKey,
        long expUnixSeconds,
        Guid? userId = null)
    {
        if (string.IsNullOrWhiteSpace(signingKey))
        {
            throw new InvalidOperationException("Signing key is required to sign media URLs.");
        }

        var normalizedKey = NormalizeStorageKey(storageKey);
        var payload = $"{purpose}|{normalizedKey}|{expUnixSeconds}|{(userId.HasValue ? userId.Value.ToString("N") : string.Empty)}";
        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(signingKey));
        var hash = hmac.ComputeHash(Encoding.UTF8.GetBytes(payload));
        return Base64UrlEncode(hash);
    }

    public static bool TryVerify(
        string? signingKey,
        string purpose,
        string? storageKey,
        string? sig,
        long? exp,
        Guid? userId = null,
        DateTimeOffset? now = null)
    {
        if (string.IsNullOrWhiteSpace(signingKey) ||
            string.IsNullOrWhiteSpace(purpose) ||
            string.IsNullOrWhiteSpace(storageKey) ||
            string.IsNullOrWhiteSpace(sig) ||
            !exp.HasValue)
        {
            return false;
        }

        var normalizedKey = NormalizeStorageKey(storageKey);
        if (string.IsNullOrWhiteSpace(normalizedKey) || normalizedKey.Contains("..", StringComparison.Ordinal))
        {
            return false;
        }

        var currentUnix = (now ?? DateTimeOffset.UtcNow).ToUnixTimeSeconds();
        if (exp.Value < currentUnix)
        {
            return false;
        }

        var expected = Sign(signingKey, purpose, normalizedKey, exp.Value, userId);
        var providedBytes = Encoding.UTF8.GetBytes(sig.Trim());
        var expectedBytes = Encoding.UTF8.GetBytes(expected);
        return CryptographicOperations.FixedTimeEquals(providedBytes, expectedBytes);
    }

    public static string BuildSignedUrl(
        string endpointPath,
        string signingKey,
        string purpose,
        string storageKey,
        TimeSpan ttl,
        Guid? userId = null,
        DateTimeOffset? now = null)
    {
        var normalizedKey = NormalizeStorageKey(storageKey);
        var effectiveTtl = ttl > TimeSpan.Zero ? ttl : TimeSpan.FromMinutes(15);
        var exp = (now ?? DateTimeOffset.UtcNow).Add(effectiveTtl).ToUnixTimeSeconds();
        var sig = Sign(signingKey, purpose, normalizedKey, exp, userId);
        var separator = endpointPath.Contains('?', StringComparison.Ordinal) ? '&' : '?';
        return $"{endpointPath}{separator}key={Uri.EscapeDataString(normalizedKey)}&exp={exp}&sig={Uri.EscapeDataString(sig)}";
    }

    private static string Base64UrlEncode(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
