using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DNTU.SkillBridge.Application.Common.Options;
using DNTU.SkillBridge.Application.Integrations;
using DNTU.SkillBridge.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace DNTU.SkillBridge.Infrastructure.Integrations;

/// <summary>
/// Google Calendar based Meet-room creation. Uses the stored refresh token to mint short-lived
/// access tokens and inserts Calendar events with conferenceDataVersion=1 — Google returns a real
/// Meet room (https://meet.google.com/xxx-yyyy-zzz) attached to the event.
/// </summary>
public sealed class GoogleCalendarService(
    HttpClient httpClient,
    AppDbContext dbContext,
    IOptions<GoogleCalendarOptions> calendarOptions,
    IOptions<JwtOptions> jwtOptions,
    ILogger<GoogleCalendarService> logger) : IGoogleMeetLinkService
{
    private const string AuthEndpoint = "https://accounts.google.com/o/oauth2/v2/auth";
    private const string TokenEndpoint = "https://oauth2.googleapis.com/token";
    private const string CalendarEventsEndpoint = "https://www.googleapis.com/calendar/v3/calendars/primary/events";
    private const string CalendarEventsScope = "https://www.googleapis.com/auth/calendar.events openid email";
    private const string EncryptedTokenPrefix = "enc:v1:";
    private static readonly byte[] HkdfInfo = Encoding.UTF8.GetBytes("DNTU.SkillBridge.GoogleCalendar.RefreshToken.v1");
    private static readonly TimeSpan StateLifetime = TimeSpan.FromMinutes(10);

    private readonly GoogleCalendarOptions _options = calendarOptions.Value;
    private readonly string _stateKey = !string.IsNullOrWhiteSpace(calendarOptions.Value.StateSigningKey)
        ? calendarOptions.Value.StateSigningKey
        : jwtOptions.Value.SigningKey;
    private readonly string _encryptionKeyMaterial = !string.IsNullOrWhiteSpace(calendarOptions.Value.TokenEncryptionKey)
        ? calendarOptions.Value.TokenEncryptionKey
        : !string.IsNullOrWhiteSpace(calendarOptions.Value.StateSigningKey)
            ? calendarOptions.Value.StateSigningKey
            : jwtOptions.Value.SigningKey;

    public string BuildAuthorizationUrl(Guid userId, string? redirectUriOverride = null, string? returnPath = null)
    {
        if (!_options.IsConfigured) throw new InvalidOperationException("GoogleCalendar integration is not configured.");
        var redirectUri = ResolveRedirectUri(redirectUriOverride);
        var state = SignState(userId, returnPath);
        var query = new Dictionary<string, string>
        {
            ["client_id"] = _options.ClientId!,
            ["redirect_uri"] = redirectUri,
            ["response_type"] = "code",
            ["scope"] = CalendarEventsScope,
            ["access_type"] = "offline",
            ["prompt"] = "consent",
            ["state"] = state
        };
        return AuthEndpoint + "?" + string.Join("&", query.Select(kv => $"{kv.Key}={Uri.EscapeDataString(kv.Value)}"));
    }

    public async Task<bool> CompleteAuthorizationAsync(Guid userId, string code, string? redirectUriOverride = null, CancellationToken cancellationToken = default)
    {
        if (!_options.IsConfigured) return false;
        var redirectUri = ResolveRedirectUri(redirectUriOverride);

        var token = await RequestTokenAsync(new Dictionary<string, string>
        {
            ["client_id"] = _options.ClientId!,
            ["client_secret"] = _options.ClientSecret!,
            ["code"] = code,
            ["grant_type"] = "authorization_code",
            ["redirect_uri"] = redirectUri
        }, cancellationToken);
        if (token is null || string.IsNullOrWhiteSpace(token.RefreshToken)) return false;
        // A refresh token without the Calendar scope would fail on every later Meet-link creation
        // (ACCESS_TOKEN_SCOPE_INSUFFICIENT) — reject the connection up front instead.
        if (!string.IsNullOrWhiteSpace(token.Scope) && !token.Scope.Contains("auth/calendar.events", StringComparison.Ordinal))
        {
            logger.LogWarning("Google consent granted scope '{Scope}' without calendar.events — ask the user to re-connect after adding the scope to the OAuth consent screen.", token.Scope);
            return false;
        }

        var email = DecodeJwtEmail(token.IdToken) ?? "google-user";
        var protectedRefreshToken = ProtectRefreshToken(token.RefreshToken);
        var existing = await dbContext.GoogleCalendarIntegrations.SingleOrDefaultAsync(item => item.UserId == userId, cancellationToken);
        if (existing is null)
        {
            dbContext.GoogleCalendarIntegrations.Add(new Domain.Integrations.GoogleCalendarIntegration(userId, email, protectedRefreshToken));
        }
        else
        {
            existing.UpdateTokens(email, protectedRefreshToken);
        }
        await dbContext.SaveChangesAsync(cancellationToken);
        return true;
    }

    public async Task<(bool Connected, string? Email)> GetStatusAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var integration = await dbContext.GoogleCalendarIntegrations.AsNoTracking()
            .SingleOrDefaultAsync(item => item.UserId == userId, cancellationToken);
        return (integration is not null, integration?.ConnectedEmail);
    }

    public async Task DisconnectAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var integration = await dbContext.GoogleCalendarIntegrations.SingleOrDefaultAsync(item => item.UserId == userId, cancellationToken);
        if (integration is null) return;
        dbContext.GoogleCalendarIntegrations.Remove(integration);
        await dbContext.SaveChangesAsync(cancellationToken);
    }

    public async Task<(GoogleLinkOutcome Outcome, GoogleMeetLinkResponse? Link)> CreateMeetLinkAsync(Guid userId, GoogleMeetLinkRequest request, CancellationToken cancellationToken = default)
    {
        if (!_options.IsConfigured) return (GoogleLinkOutcome.NotConfigured, null);
        var integration = await dbContext.GoogleCalendarIntegrations.AsNoTracking()
            .SingleOrDefaultAsync(item => item.UserId == userId, cancellationToken);
        if (integration is null) return (GoogleLinkOutcome.NotConnected, null);

        var rawRefreshToken = UnprotectRefreshToken(integration.RefreshToken);
        var accessToken = await RefreshAccessTokenAsync(rawRefreshToken, cancellationToken);
        if (string.IsNullOrWhiteSpace(accessToken)) return (GoogleLinkOutcome.Failed, null);

        var payload = new
        {
            summary = request.Title,
            description = request.Description,
            start = new { dateTime = request.StartAt.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'") },
            end = new { dateTime = request.EndAt.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'") },
            conferenceData = new
            {
                createRequest = new
                {
                    requestId = $"skillbridge-{Guid.NewGuid():N}",
                    conferenceSolutionKey = new { type = "hangoutsMeet" }
                }
            }
        };

        using var httpResponse = new HttpRequestMessage(HttpMethod.Post, CalendarEventsEndpoint + "?conferenceDataVersion=1")
        {
            Content = JsonContent.Create(payload)
        };
        httpResponse.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await httpClient.SendAsync(httpResponse, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            logger.LogWarning("Google Calendar event creation failed for user {UserId}: HTTP {Status} {Body}", userId, (int)response.StatusCode, await response.Content.ReadAsStringAsync(cancellationToken));
            return (GoogleLinkOutcome.Failed, null);
        }

        var json = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: cancellationToken);
        var meetUrl = json.TryGetProperty("hangoutLink", out var hangoutLink) && hangoutLink.ValueKind == JsonValueKind.String
            ? hangoutLink.GetString()
            : null;
        if (string.IsNullOrWhiteSpace(meetUrl) && json.TryGetProperty("conferenceData", out var conference) && conference.TryGetProperty("entryPoints", out var entryPoints))
        {
            meetUrl = entryPoints.EnumerateArray()
                .Where(ep => ep.TryGetProperty("entryPointType", out var t) && t.ValueKind == JsonValueKind.String && t.GetString() == "video")
                .Select(ep => ep.TryGetProperty("uri", out var uri) ? uri.GetString() : null)
                .FirstOrDefault(u => !string.IsNullOrWhiteSpace(u));
        }
        var eventId = json.TryGetProperty("id", out var idProp) && idProp.ValueKind == JsonValueKind.String ? idProp.GetString() : null;
        if (string.IsNullOrWhiteSpace(meetUrl)) return (GoogleLinkOutcome.Failed, null);

        return (GoogleLinkOutcome.Success, new GoogleMeetLinkResponse(meetUrl!, eventId ?? string.Empty));
    }

    // ---- OAuth state signing (anti-CSRF / anti-replay) ----

    public static bool TryReadState(string state, string signingKey, out Guid userId) =>
        TryReadState(state, signingKey, out userId, out _);

    public static bool TryReadState(string state, string signingKey, out Guid userId, out string returnPath)
    {
        userId = Guid.Empty;
        returnPath = "/company/meetings";
        if (string.IsNullOrWhiteSpace(state)) return false;

        var parts = state.Split('.', 2);
        if (parts.Length != 2) return false;

        string payload;
        try
        {
            payload = Encoding.UTF8.GetString(Base64UrlDecode(parts[0]));
        }
        catch (FormatException)
        {
            return false;
        }

        var expectedSignature = ComputeSignature(payload, signingKey);
        byte[] providedSignature;
        try
        {
            providedSignature = Base64UrlDecode(parts[1]);
        }
        catch (FormatException)
        {
            return false;
        }
        if (!CryptographicOperations.FixedTimeEquals(expectedSignature, providedSignature)) return false;

        var segments = payload.Split('|');
        if (segments.Length is < 3 or > 4 || !Guid.TryParseExact(segments[0], "N", out userId)) return false;
        if (segments.Length == 4)
        {
            returnPath = SanitizeReturnPath(segments[3]);
        }
        if (!long.TryParse(segments[1], out var expiryUnix) || DateTimeOffset.FromUnixTimeSeconds(expiryUnix) < DateTimeOffset.UtcNow) return false;
        return true;
    }

    public static string SanitizeReturnPath(string? returnPath)
    {
        if (string.IsNullOrWhiteSpace(returnPath)) return "/company/meetings";
        var trimmed = returnPath.Trim();
        if (trimmed.StartsWith("//", StringComparison.Ordinal) ||
            trimmed.Contains('\\', StringComparison.Ordinal) ||
            trimmed.Contains('?', StringComparison.Ordinal) ||
            trimmed.Contains('#', StringComparison.Ordinal) ||
            trimmed.Any(char.IsControl))
        {
            return "/company/meetings";
        }

        return trimmed.StartsWith("/company/", StringComparison.OrdinalIgnoreCase) ||
               trimmed.StartsWith("/lecturer/", StringComparison.OrdinalIgnoreCase) ||
               trimmed.StartsWith("/student/", StringComparison.OrdinalIgnoreCase) ||
               trimmed.StartsWith("/admin/", StringComparison.OrdinalIgnoreCase)
            ? trimmed
            : "/company/meetings";
    }

    public static string ProtectToken(string plaintext, string keyMaterial)
    {
        if (string.IsNullOrWhiteSpace(plaintext)) return string.Empty;
        var key = DeriveEncryptionKey(keyMaterial);
        var nonce = RandomNumberGenerator.GetBytes(AesGcm.NonceByteSizes.MaxSize);
        var plaintextBytes = Encoding.UTF8.GetBytes(plaintext);
        var ciphertext = new byte[plaintextBytes.Length];
        var tag = new byte[AesGcm.TagByteSizes.MaxSize];
        using var aes = new AesGcm(key, AesGcm.TagByteSizes.MaxSize);
        aes.Encrypt(nonce, plaintextBytes, ciphertext, tag);

        var combined = new byte[nonce.Length + tag.Length + ciphertext.Length];
        Buffer.BlockCopy(nonce, 0, combined, 0, nonce.Length);
        Buffer.BlockCopy(tag, 0, combined, nonce.Length, tag.Length);
        Buffer.BlockCopy(ciphertext, 0, combined, nonce.Length + tag.Length, ciphertext.Length);
        return EncryptedTokenPrefix + Convert.ToBase64String(combined);
    }

    public static string UnprotectToken(string stored, string keyMaterial)
    {
        if (string.IsNullOrWhiteSpace(stored)) return string.Empty;
        if (!stored.StartsWith(EncryptedTokenPrefix, StringComparison.Ordinal))
        {
            return stored;
        }

        var combined = Convert.FromBase64String(stored[EncryptedTokenPrefix.Length..]);
        var nonceSize = AesGcm.NonceByteSizes.MaxSize;
        var tagSize = AesGcm.TagByteSizes.MaxSize;
        if (combined.Length <= nonceSize + tagSize)
        {
            throw new CryptographicException("Encrypted Google Calendar token payload is truncated.");
        }

        var nonce = combined.AsSpan(0, nonceSize);
        var tag = combined.AsSpan(nonceSize, tagSize);
        var ciphertext = combined.AsSpan(nonceSize + tagSize);
        var plaintext = new byte[ciphertext.Length];
        var key = DeriveEncryptionKey(keyMaterial);
        using var aes = new AesGcm(key, tagSize);
        aes.Decrypt(nonce, ciphertext, tag, plaintext);
        return Encoding.UTF8.GetString(plaintext);
    }

    private string ProtectRefreshToken(string plaintext) => ProtectToken(plaintext, _encryptionKeyMaterial);

    private string UnprotectRefreshToken(string stored) => UnprotectToken(stored, _encryptionKeyMaterial);

    private static byte[] DeriveEncryptionKey(string keyMaterial) =>
        HKDF.DeriveKey(HashAlgorithmName.SHA256, Encoding.UTF8.GetBytes(keyMaterial), 32, info: HkdfInfo);

    private string SignState(Guid userId, string? returnPath)
    {
        var safeReturnPath = SanitizeReturnPath(returnPath);
        var payload = $"{userId:N}|{DateTimeOffset.UtcNow.Add(StateLifetime).ToUnixTimeSeconds()}|{Guid.NewGuid():N}|{safeReturnPath}";
        var payloadBase64Url = Base64UrlEncode(Encoding.UTF8.GetBytes(payload));
        var signatureBase64Url = Base64UrlEncode(ComputeSignature(payload, _stateKey));
        return $"{payloadBase64Url}.{signatureBase64Url}";
    }

    private static byte[] ComputeSignature(string payload, string key) =>
        new HMACSHA256(Encoding.UTF8.GetBytes(key)).ComputeHash(Encoding.UTF8.GetBytes(payload));

    private static string Base64UrlEncode(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static byte[] Base64UrlDecode(string value)
    {
        var base64 = value.Replace('-', '+').Replace('_', '/');
        return Convert.FromBase64String((base64.Length % 4) switch { 2 => base64 + "==", 3 => base64 + "=", _ => base64 });
    }

    private string? ResolveRedirectUri(string? overrideValue) =>
        overrideValue ?? _options.RedirectUri ?? throw new InvalidOperationException("GoogleCalendar redirect URI is not configured.");

    private async Task<string?> RefreshAccessTokenAsync(string refreshToken, CancellationToken cancellationToken)
    {
        var token = await RequestTokenAsync(new Dictionary<string, string>
        {
            ["client_id"] = _options.ClientId!,
            ["client_secret"] = _options.ClientSecret!,
            ["refresh_token"] = refreshToken,
            ["grant_type"] = "refresh_token"
        }, cancellationToken);
        return token?.AccessToken;
    }

    private async Task<GoogleTokenResponse?> RequestTokenAsync(Dictionary<string, string> form, CancellationToken cancellationToken)
    {
        using var content = new FormUrlEncodedContent(form);
        using var response = await httpClient.PostAsync(TokenEndpoint, content, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            logger.LogWarning("Google token request failed: HTTP {Status} {Body}", (int)response.StatusCode, await response.Content.ReadAsStringAsync(cancellationToken));
            return null;
        }
        return await response.Content.ReadFromJsonAsync<GoogleTokenResponse>(cancellationToken: cancellationToken);
    }

    private static string? DecodeJwtEmail(string? idToken)
    {
        if (string.IsNullOrWhiteSpace(idToken)) return null;
        var parts = idToken.Split('.');
        if (parts.Length < 2) return null;
        try
        {
            var payloadJson = Encoding.UTF8.GetString(Base64UrlDecode(parts[1]));
            using var document = JsonDocument.Parse(payloadJson);
            return document.RootElement.TryGetProperty("email", out var email) && email.ValueKind == JsonValueKind.String ? email.GetString() : null;
        }
        catch (FormatException)
        {
            return null;
        }
    }

    private sealed record GoogleTokenResponse(
        [property: System.Text.Json.Serialization.JsonPropertyName("access_token")] string AccessToken,
        [property: System.Text.Json.Serialization.JsonPropertyName("refresh_token")] string? RefreshToken,
        [property: System.Text.Json.Serialization.JsonPropertyName("id_token")] string? IdToken,
        [property: System.Text.Json.Serialization.JsonPropertyName("scope")] string? Scope);
}
