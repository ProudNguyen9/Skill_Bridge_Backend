using System.Security.Cryptography;
using DNTU.SkillBridge.Application.Common.Options;
using DNTU.SkillBridge.Infrastructure.AiAssistant;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;

namespace DNTU.SkillBridge.IntegrationTests.AiAssistant;

public sealed class AiSecretProtectorTests
{
    private static AiSecretProtector CreateProtector()
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Ai:EncryptionKey"] = "unit-test-ai-vault-secret-key-at-least-64-characters-long-for-aes256gcm!!",
            })
            .Build();

        var jwt = Options.Create(new JwtOptions
        {
            Issuer = "test",
            Audience = "test",
            SigningKey = new string('K', 64),
        });

        return new AiSecretProtector(config, jwt);
    }

    [Fact]
    public void EncryptDecrypt_RoundTripsAndUsesUniqueNonces()
    {
        var protector = CreateProtector();
        const string secret = "AIzaSyDNTU_SkillBridge_Secret_Key_987654";

        var cipher1 = protector.Encrypt(secret);
        var cipher2 = protector.Encrypt(secret);

        Assert.StartsWith("v1:", cipher1);
        Assert.NotEqual(cipher1, cipher2);
        Assert.DoesNotContain(secret, cipher1);
        Assert.Equal(secret, protector.Decrypt(cipher1));
        Assert.Equal(secret, protector.Decrypt(cipher2));
    }

    [Fact]
    public void Decrypt_ThrowsWhenCiphertextTampered()
    {
        var protector = CreateProtector();
        var cipher = protector.Encrypt("sk-live-super-secret-value-123456");

        var raw = Convert.FromBase64String(cipher["v1:".Length..]);
        raw[^1] ^= 0xFF;
        var tampered = "v1:" + Convert.ToBase64String(raw);

        Assert.ThrowsAny<CryptographicException>(() => protector.Decrypt(tampered));
    }

    [Fact]
    public void Mask_HidesMiddleCharactersSafely()
    {
        var protector = CreateProtector();
        Assert.Equal("AIza••••7890", protector.Mask("  AIzaTestSecretKey7890  "));
        Assert.Equal("••••ef", protector.Mask("abcdef"));
    }
}
