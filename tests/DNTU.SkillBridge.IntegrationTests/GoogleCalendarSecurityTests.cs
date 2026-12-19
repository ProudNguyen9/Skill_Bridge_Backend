using System.Web;
using DNTU.SkillBridge.Application.Common.Options;
using DNTU.SkillBridge.Infrastructure.Integrations;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace DNTU.SkillBridge.IntegrationTests;

public sealed class GoogleCalendarSecurityTests
{
    private const string SigningKey = "unit-test-google-calendar-signing-key-with-at-least-sixty-four-chars";
    private const string EncryptionKey = "unit-test-google-calendar-encryption-key-with-enough-entropy-0001";

    [Fact]
    public void ProtectToken_EncryptsWithPrefix_AndRoundTripsToOriginal()
    {
        const string plaintext = "1//0gFakeRefreshTokenValueForGoogleCalendarApiTesting";

        var protectedValue = GoogleCalendarService.ProtectToken(plaintext, EncryptionKey);

        Assert.StartsWith("enc:v1:", protectedValue, StringComparison.Ordinal);
        Assert.NotEqual(plaintext, protectedValue);
        Assert.DoesNotContain(plaintext, protectedValue, StringComparison.Ordinal);
        Assert.Equal(plaintext, GoogleCalendarService.UnprotectToken(protectedValue, EncryptionKey));
    }

    [Fact]
    public void UnprotectToken_SupportsLegacyPlaintextRows()
    {
        const string legacyPlaintext = "1//0gLegacyPlaintextToken";

        var resolved = GoogleCalendarService.UnprotectToken(legacyPlaintext, EncryptionKey);

        Assert.Equal(legacyPlaintext, resolved);
    }

    [Fact]
    public void BuildAuthorizationUrl_AndTryReadState_PreserveRoleReturnPath_AndSanitizeUnsafePaths()
    {
        var userId = Guid.NewGuid();
        var service = new GoogleCalendarService(
            new HttpClient(),
            null!,
            Options.Create(new GoogleCalendarOptions
            {
                ClientId = "test-client-id",
                ClientSecret = "test-client-secret",
                RedirectUri = "https://api.example.com/api/v1/integrations/google/callback",
                StateSigningKey = SigningKey,
                TokenEncryptionKey = EncryptionKey
            }),
            Options.Create(new JwtOptions { SigningKey = SigningKey }),
            NullLogger<GoogleCalendarService>.Instance);

        var lecturerAuthUrl = service.BuildAuthorizationUrl(userId, returnPath: "/lecturer/schedule");
        var lecturerState = HttpUtility.ParseQueryString(new Uri(lecturerAuthUrl).Query)["state"]!;
        Assert.True(GoogleCalendarService.TryReadState(lecturerState, SigningKey, out var parsedUserId, out var parsedPath));
        Assert.Equal(userId, parsedUserId);
        Assert.Equal("/lecturer/schedule", parsedPath);

        var unsafeAuthUrl = service.BuildAuthorizationUrl(userId, returnPath: "https://evil.example.com/phish");
        var unsafeState = HttpUtility.ParseQueryString(new Uri(unsafeAuthUrl).Query)["state"]!;
        Assert.True(GoogleCalendarService.TryReadState(unsafeState, SigningKey, out var unsafeUserId, out var sanitizedPath));
        Assert.Equal(userId, unsafeUserId);
        Assert.Equal("/company/meetings", sanitizedPath);
    }
}
