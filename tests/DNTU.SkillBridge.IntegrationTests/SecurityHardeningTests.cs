using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using DNTU.SkillBridge.Domain.Identity;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;

namespace DNTU.SkillBridge.IntegrationTests;

[Collection(CatalogApiCollection.Name)]
public sealed class SecurityHardeningTests(CatalogApiFactory factory)
{
    private static readonly JsonSerializerOptions Json = CatalogApiJson.Options;
    private const string SigningKey = "integration-tests-signing-key-with-at-least-sixty-four-characters-0001";

    [Fact]
    public async Task GoogleLogin_DevToken_IsRejectedOutsideDevelopmentAndForAdmins()
    {
        var adminEmail = $"sec-admin-{Guid.NewGuid():N}@dntu.edu.vn";
        await SeedUserAsync(adminEmail, RoleNames.Admin);

        // Default CatalogApiFactory runs in "Test" environment (non-Development).
        using (var client = factory.CreateClient())
        {
            using var nonDevRes = await client.PostAsJsonAsync("/api/v1/auth/google", new
            {
                credential = $"dev-google-token:{adminEmail}:Attacker:dev-sub-attacker"
            }, Json);
            Assert.Equal(HttpStatusCode.Unauthorized, nonDevRes.StatusCode);
        }

        // Even if Development + AllowDevGoogleToken are enabled, Admin/SuperAdmin cannot use dev-google-token.
        using var devFactory = factory.WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Development");
            builder.UseSetting("ConnectionStrings:Default", factory.ConnectionString);
            builder.UseSetting("Jwt:SigningKey", SigningKey);
            builder.UseSetting("Authentication:AllowDevGoogleToken", "true");
            builder.UseSetting("Authentication:AllowLocalTestDomain", "true");
            builder.UseSetting("Authentication:SeedTestAccounts", "false");
        });

        using var devClient = devFactory.CreateClient();
        using var adminDevTokenRes = await devClient.PostAsJsonAsync("/api/v1/auth/google", new
        {
            credential = $"dev-google-token:{adminEmail}:Attacker:dev-sub-admin-bypass"
        }, Json);
        Assert.Equal(HttpStatusCode.Unauthorized, adminDevTokenRes.StatusCode);
    }

    [Theory]
    [InlineData("/api/v1/files/raw?queryKey=C:/Windows/win.ini")]
    [InlineData("/api/v1/files/raw?queryKey=C:\\Windows\\System32\\drivers\\etc\\hosts")]
    [InlineData("/api/v1/files/raw?queryKey=../appsettings.json")]
    [InlineData("/api/v1/files/raw?queryKey=..\\appsettings.json")]
    [InlineData("/api/v1/files/view?key=C:/Windows/win.ini")]
    [InlineData("/api/v1/files/view?key=../appsettings.json")]
    public async Task FilesRaw_And_View_BlockWindowsDrivePathAndTraversalLfi(string url)
    {
        using var client = factory.CreateClient();
        using var response = await client.GetAsync(url);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task FilesUpload_RejectsHtmlSvgAndSpoofedFiles_AndServesSafeFilesWithNosniff()
    {
        var userId = await SeedUserAsync($"sec-uploader-{Guid.NewGuid():N}@skillbridge.local", RoleNames.Student);
        using var client = CreateJwtClient(factory, RoleNames.Student, userId);

        // 1. Reject .html upload
        using (var htmlForm = new MultipartFormDataContent())
        {
            var htmlContent = new ByteArrayContent("<html><script>alert(1)</script></html>"u8.ToArray());
            htmlContent.Headers.ContentType = new MediaTypeHeaderValue("text/html");
            htmlForm.Add(htmlContent, "file", "xss.html");
            using var res = await client.PostAsync("/api/v1/files", htmlForm);
            Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        }

        // 2. Reject .svg upload
        using (var svgForm = new MultipartFormDataContent())
        {
            var svgContent = new ByteArrayContent("<svg xmlns=\"http://www.w3.org/2000/svg\" onload=\"alert(1)\"/>"u8.ToArray());
            svgContent.Headers.ContentType = new MediaTypeHeaderValue("image/svg+xml");
            svgForm.Add(svgContent, "file", "badge.svg");
            using var res = await client.PostAsync("/api/v1/files", svgForm);
            Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        }

        // 3. Reject spoofed .png with HTML payload
        using (var spoofForm = new MultipartFormDataContent())
        {
            var spoofContent = new ByteArrayContent("<html>alert(1)</html>"u8.ToArray());
            spoofContent.Headers.ContentType = new MediaTypeHeaderValue("image/png");
            spoofForm.Add(spoofContent, "file", "fake.png");
            using var res = await client.PostAsync("/api/v1/files", spoofForm);
            Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        }

        // 4. Reject customKey traversal/drive path
        byte[] pngBytes = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=");
        using (var badKeyForm = new MultipartFormDataContent())
        {
            var pngContent = new ByteArrayContent(pngBytes);
            pngContent.Headers.ContentType = new MediaTypeHeaderValue("image/png");
            badKeyForm.Add(pngContent, "file", "ok.png");
            badKeyForm.Add(new StringContent("C:/evil/ok.png"), "customKey");
            using var res = await client.PostAsync("/api/v1/files", badKeyForm);
            Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        }

        // 5. Accept valid PNG and verify safe headers on /api/v1/files/raw and /uploads/{key}
        string uploadedKey;
        using (var goodForm = new MultipartFormDataContent())
        {
            var pngContent = new ByteArrayContent(pngBytes);
            pngContent.Headers.ContentType = new MediaTypeHeaderValue("image/png");
            goodForm.Add(pngContent, "file", "safe-avatar.png");
            using var res = await client.PostAsync("/api/v1/files", goodForm);
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
            using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync());
            uploadedKey = doc.RootElement.GetProperty("key").GetString()!;
        }

        var rawKey = uploadedKey.StartsWith("uploads/", StringComparison.OrdinalIgnoreCase)
            ? uploadedKey["uploads/".Length..]
            : uploadedKey;

        using var anon = factory.CreateClient();
        using var rawRes = await anon.GetAsync($"/api/v1/files/raw?queryKey={Uri.EscapeDataString(rawKey)}");
        Assert.Equal(HttpStatusCode.OK, rawRes.StatusCode);
        Assert.True(rawRes.Headers.TryGetValues("X-Content-Type-Options", out var rawNoSniff));
        Assert.Contains("nosniff", rawNoSniff);

        using var staticRes = await anon.GetAsync($"/uploads/{rawKey}");
        Assert.Equal(HttpStatusCode.OK, staticRes.StatusCode);
        Assert.True(staticRes.Headers.TryGetValues("X-Content-Type-Options", out var staticNoSniff));
        Assert.Contains("nosniff", staticNoSniff);
    }

    [Fact]
    public async Task Register_LocalTestDomain_IsRejectedAndNotAutoVerified_WhenDisabled()
    {
        using var restrictedFactory = factory.WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Test");
            builder.UseSetting("ConnectionStrings:Default", factory.ConnectionString);
            builder.UseSetting("Jwt:SigningKey", SigningKey);
            builder.UseSetting("Authentication:AllowLocalTestDomain", "false");
            builder.UseSetting("RateLimiting:DisableForTests", "true");
        });

        using var client = restrictedFactory.CreateClient();
        var studentEmail = $"local-student-{Guid.NewGuid():N}@skillbridge.local";
        using var studentRegister = await client.PostAsJsonAsync("/api/v1/auth/register", new
        {
            email = studentEmail,
            displayName = "Local Domain Student",
            studentCode = "22" + Random.Shared.Next(100000, 999999),
            password = "StrongPassword#2026",
            accountType = "Student"
        }, Json);
        Assert.Equal(HttpStatusCode.BadRequest, studentRegister.StatusCode);

        var companyEmail = $"local-company-{Guid.NewGuid():N}@skillbridge.local";
        using var companyRegister = await client.PostAsJsonAsync("/api/v1/auth/register", new
        {
            email = companyEmail,
            displayName = "Local Domain Company",
            companyName = "Local Domain Co",
            password = "StrongPassword#2026",
            accountType = "Company"
        }, Json);
        Assert.Equal(HttpStatusCode.Created, companyRegister.StatusCode);

        // Must NOT be auto-verified: login without OTP verification must fail with 401.
        using var loginRes = await client.PostAsJsonAsync("/api/v1/auth/login", new
        {
            email = companyEmail,
            password = "StrongPassword#2026"
        }, Json);
        Assert.Equal(HttpStatusCode.Unauthorized, loginRes.StatusCode);
    }

    [Fact]
    public async Task AuthAndAiAttachmentEndpoints_EnforceRateLimiting()
    {
        using var rateLimitedFactory = factory.WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Test");
            builder.UseSetting("ConnectionStrings:Default", factory.ConnectionString);
            builder.UseSetting("Jwt:SigningKey", SigningKey);
            builder.UseSetting("Authentication:AllowLocalTestDomain", "false");
            builder.UseSetting("RateLimiting:DisableForTests", "false");
        });

        using var client = rateLimitedFactory.CreateClient();

        Assert.True(await HitsRateLimitAsync(() =>
            client.PostAsJsonAsync("/api/v1/auth/login", new { email = "nobody@example.com", password = "WrongPassword#123" }, Json),
            maxAttempts: 12));

        Assert.True(await HitsRateLimitAsync(() =>
            client.PostAsJsonAsync("/api/v1/auth/register", new { email = "bad", displayName = "X", password = "short", accountType = "Company" }, Json),
            maxAttempts: 7));

        Assert.True(await HitsRateLimitAsync(() =>
            client.PostAsJsonAsync("/api/v1/auth/verify-email", new { email = "nobody@example.com", otp = "000000" }, Json),
            maxAttempts: 7));

        Assert.True(await HitsRateLimitAsync(() =>
            client.PostAsJsonAsync("/api/v1/auth/resend-verification", new { email = "nobody@example.com" }, Json),
            maxAttempts: 5));

        Assert.True(await HitsRateLimitAsync(() =>
            client.PostAsJsonAsync("/api/v1/auth/reset-password", new { token = new string('a', 32), newPassword = "StrongPassword#2026" }, Json),
            maxAttempts: 7));

        Assert.True(await HitsRateLimitAsync(() =>
        {
            var form = new MultipartFormDataContent();
            form.Add(new ByteArrayContent("not-an-image"u8.ToArray()), "file", "bad.png");
            return client.PostAsync("/api/v1/ai-assistant/attachments", form);
        }, maxAttempts: 7));
    }

    [Fact]
    public async Task AiBootstrap_SucceedsConcurrently_AndHandlesStaleJwtUserIdWithout500()
    {
        var realUserId = await SeedUserAsync($"ai-boot-{Guid.NewGuid():N}@skillbridge.local", RoleNames.Student);
        using var realClient = CreateJwtClient(factory, RoleNames.Student, realUserId);

        // Concurrent GET /bootstrap calls for a user with no UserAiPreference row yet.
        var tasks = Enumerable.Range(0, 8)
            .Select(_ => realClient.GetAsync("/api/v1/ai-assistant/bootstrap"))
            .ToArray();
        var responses = await Task.WhenAll(tasks);
        foreach (var res in responses)
        {
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
            res.Dispose();
        }

        // Stale JWT containing a UserId that does not exist in DB must NOT crash with FK 500.
        var missingUserId = Guid.NewGuid();
        using var staleClient = CreateJwtClient(factory, RoleNames.Student, missingUserId);

        using var staleBootstrapRes = await staleClient.GetAsync("/api/v1/ai-assistant/bootstrap");
        Assert.Equal(HttpStatusCode.OK, staleBootstrapRes.StatusCode);

        using var stalePrefsGetRes = await staleClient.GetAsync("/api/v1/ai-assistant/preferences");
        Assert.Equal(HttpStatusCode.OK, stalePrefsGetRes.StatusCode);

        using var stalePrefsPutRes = await staleClient.PutAsJsonAsync("/api/v1/ai-assistant/preferences", new
        {
            assistantName = "Cú Trí Tuệ",
            personaStyle = "FRIENDLY",
            avatarSkin = "CLASSIC_OWL",
            dockSide = "RIGHT",
            bubbleScale = "NORMAL",
            proactiveFrequency = "BALANCED",
            enableActionCursorAnimation = true,
            enableSelectionPopover = true,
            enableVoiceAutoSpeak = false,
            voiceSpeechRate = 1.05m,
            preferredLanguage = "vi",
            responseLength = "BALANCED"
        }, Json);
        Assert.Equal(HttpStatusCode.Unauthorized, stalePrefsPutRes.StatusCode);
    }

    private static async Task<bool> HitsRateLimitAsync(Func<Task<HttpResponseMessage>> send, int maxAttempts)
    {
        for (var i = 0; i < maxAttempts; i++)
        {
            using var response = await send();
            if (response.StatusCode == HttpStatusCode.TooManyRequests)
            {
                return true;
            }
        }
        return false;
    }

    private async Task<Guid> SeedUserAsync(string email, string roleName)
    {
        Guid userId = Guid.Empty;
        await factory.RunWithDbContextAsync(async dbContext =>
        {
            var role = await dbContext.Roles.SingleAsync(item => item.NormalizedName == roleName);
            var user = new User(email, $"Security Test {roleName}", string.Empty);
            user.SetPasswordHash(new PasswordHasher<User>().HashPassword(user, "SecTest#2026!"));
            user.SetEmailVerified();
            user.AssignRole(role.Id);
            dbContext.Users.Add(user);
            await dbContext.SaveChangesAsync();
            userId = user.Id;
        });
        return userId;
    }

    private static HttpClient CreateJwtClient(CatalogApiFactory factory, string role, Guid userId)
    {
        var claims = new List<Claim>
        {
            new(JwtRegisteredClaimNames.Sub, userId.ToString()),
            new(ClaimTypes.NameIdentifier, userId.ToString()),
            new("session_id", Guid.NewGuid().ToString()),
            new(ClaimTypes.Role, role)
        };

        var credentials = new SigningCredentials(
            new SymmetricSecurityKey(Encoding.UTF8.GetBytes(SigningKey)),
            SecurityAlgorithms.HmacSha512);
        var token = new JwtSecurityToken(
            "DNTU.SkillBridge.Api",
            "DNTU.SkillBridge.Web",
            claims,
            DateTime.UtcNow.AddMinutes(-1),
            DateTime.UtcNow.AddMinutes(30),
            credentials);

        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", new JwtSecurityTokenHandler().WriteToken(token));
        return client;
    }
}
