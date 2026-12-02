using System.Security.Cryptography;
using System.Text;
using DNTU.SkillBridge.Application.AiAssistant.Abstractions;
using DNTU.SkillBridge.Application.Common.Options;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;

namespace DNTU.SkillBridge.Infrastructure.AiAssistant;

/// <summary>
/// Mã hóa API Key AI bằng AES-256-GCM với khóa dẫn xuất HKDF-SHA256 từ cấu hình máy chủ,
/// đảm bảo bí mật không lưu dạng thô trong SQL Server và hoạt động ổn định qua mỗi lần restart container.
/// </summary>
public sealed class AiSecretProtector : IAiSecretEncryptionService
{
    private const string Prefix = "v1:";
    private readonly byte[] _masterKey;

    public AiSecretProtector(IConfiguration configuration, IOptions<JwtOptions> jwtOptions)
    {
        var rawSecret = configuration["Ai:EncryptionKey"];
        if (string.IsNullOrWhiteSpace(rawSecret))
        {
            rawSecret = jwtOptions.Value.SigningKey;
        }

        if (string.IsNullOrWhiteSpace(rawSecret))
        {
            throw new InvalidOperationException("Ai:EncryptionKey or Jwt:SigningKey is required to protect AI API keys.");
        }

        var ikm = Encoding.UTF8.GetBytes(rawSecret);
        var salt = Encoding.UTF8.GetBytes("DNTU.SkillBridge.AiAssistant.KeyVault.v1");
        var info = Encoding.UTF8.GetBytes("Aes256GcmApiKeyProtection");
        _masterKey = HKDF.DeriveKey(HashAlgorithmName.SHA256, ikm, 32, salt, info);
    }

    public string Encrypt(string plainText)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(plainText);
        var plainBytes = Encoding.UTF8.GetBytes(plainText.Trim());
        var nonce = RandomNumberGenerator.GetBytes(AesGcm.NonceByteSizes.MaxSize); // 12 bytes
        var cipherBytes = new byte[plainBytes.Length];
        var tag = new byte[AesGcm.TagByteSizes.MaxSize]; // 16 bytes

        using var aes = new AesGcm(_masterKey, AesGcm.TagByteSizes.MaxSize);
        aes.Encrypt(nonce, plainBytes, cipherBytes, tag);

        var combined = new byte[nonce.Length + tag.Length + cipherBytes.Length];
        Buffer.BlockCopy(nonce, 0, combined, 0, nonce.Length);
        Buffer.BlockCopy(tag, 0, combined, nonce.Length, tag.Length);
        Buffer.BlockCopy(cipherBytes, 0, combined, nonce.Length + tag.Length, cipherBytes.Length);
        return Prefix + Convert.ToBase64String(combined);
    }

    public string Decrypt(string cipherText)
    {
        if (string.IsNullOrWhiteSpace(cipherText)) return string.Empty;
        if (!cipherText.StartsWith(Prefix, StringComparison.Ordinal))
        {
            return cipherText;
        }

        var combined = Convert.FromBase64String(cipherText[Prefix.Length..]);
        const int nonceSize = 12;
        const int tagSize = 16;
        if (combined.Length <= nonceSize + tagSize)
        {
            throw new CryptographicException("Invalid encrypted AI API key payload.");
        }

        var nonce = combined.AsSpan(0, nonceSize);
        var tag = combined.AsSpan(nonceSize, tagSize);
        var cipherBytes = combined.AsSpan(nonceSize + tagSize);
        var plainBytes = new byte[cipherBytes.Length];

        using var aes = new AesGcm(_masterKey, tagSize);
        aes.Decrypt(nonce, cipherBytes, tag, plainBytes);
        return Encoding.UTF8.GetString(plainBytes);
    }

    public string Mask(string plainText)
    {
        var trimmed = plainText.Trim();
        if (trimmed.Length <= 8) return "••••" + trimmed[^Math.Min(2, trimmed.Length)..];
        return $"{trimmed[..4]}••••{trimmed[^4..]}";
    }
}
