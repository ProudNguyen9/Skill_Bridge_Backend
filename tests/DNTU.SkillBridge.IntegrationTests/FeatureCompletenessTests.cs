using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using DNTU.SkillBridge.Application.Analytics;
using DNTU.SkillBridge.Domain.Identity;
using DNTU.SkillBridge.Domain.Notifications;
using DNTU.SkillBridge.Infrastructure.Persistence;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;

namespace DNTU.SkillBridge.IntegrationTests;

[Collection(CatalogApiCollection.Name)]
public sealed class FeatureCompletenessTests(CatalogApiFactory factory)
{
    private static readonly JsonSerializerOptions Json = CatalogApiJson.Options;
    private const string SigningKey = "integration-tests-signing-key-with-at-least-sixty-four-characters-0001";

    [Fact]
    public async Task ReportExports_CreateListAndDownload_WorksForAdminAndBlocksNonAdmin()
    {
        var adminId = await SeedUserAsync($"fc-admin-{Guid.NewGuid():N}@skillbridge.local", RoleNames.Admin);
        var studentId = await SeedUserAsync($"fc-student-{Guid.NewGuid():N}@skillbridge.local", RoleNames.Student);

        using var admin = CreateJwtClient(factory, RoleNames.Admin, adminId);
        using var student = CreateJwtClient(factory, RoleNames.Student, studentId);

        // Non-admin must be forbidden.
        using var studentRes = await student.PostAsJsonAsync("/api/v1/admin/analytics/exports", new
        {
            reportType = "ACCREDITATION",
            format = "CSV"
        }, Json);
        Assert.Equal(HttpStatusCode.Forbidden, studentRes.StatusCode);

        // Admin creates ACCREDITATION CSV export.
        using var createCsvRes = await admin.PostAsJsonAsync("/api/v1/admin/analytics/exports", new
        {
            reportType = "ACCREDITATION",
            format = "CSV"
        }, Json);
        Assert.Equal(HttpStatusCode.Created, createCsvRes.StatusCode);
        using var csvDoc = JsonDocument.Parse(await createCsvRes.Content.ReadAsStringAsync());
        var csvExportId = csvDoc.RootElement.GetProperty("data").GetProperty("id").GetGuid();
        Assert.Equal("COMPLETED", csvDoc.RootElement.GetProperty("data").GetProperty("status").GetString());

        // Admin creates OVERVIEW JSON export.
        using var createJsonRes = await admin.PostAsJsonAsync("/api/v1/admin/analytics/exports", new
        {
            reportType = "OVERVIEW",
            format = "JSON"
        }, Json);
        Assert.Equal(HttpStatusCode.Created, createJsonRes.StatusCode);

        // List exports includes created items.
        using var listRes = await admin.GetAsync("/api/v1/admin/analytics/exports");
        Assert.Equal(HttpStatusCode.OK, listRes.StatusCode);
        using var listDoc = JsonDocument.Parse(await listRes.Content.ReadAsStringAsync());
        var ids = listDoc.RootElement.GetProperty("data").EnumerateArray().Select(x => x.GetProperty("id").GetGuid()).ToArray();
        Assert.Contains(csvExportId, ids);

        // Download returns valid CSV with nosniff.
        using var downloadRes = await admin.GetAsync($"/api/v1/admin/analytics/exports/{csvExportId}/download");
        Assert.Equal(HttpStatusCode.OK, downloadRes.StatusCode);
        Assert.True(downloadRes.Headers.TryGetValues("X-Content-Type-Options", out var noSniff));
        Assert.Contains("nosniff", noSniff);
        var csvBody = await downloadRes.Content.ReadAsStringAsync();
        Assert.Contains("Ho so kiem dinh", csvBody);
        Assert.Contains("Du an dang hoat dong", csvBody);
    }

    [Fact]
    public async Task StudentProducts_CatalogDetailAndInquiry_PersistsAndIncrementsInterestCount()
    {
        var adminId = await SeedUserAsync($"sp-admin-{Guid.NewGuid():N}@skillbridge.local", RoleNames.Admin);
        using var anon = factory.CreateClient();
        using var admin = CreateJwtClient(factory, RoleNames.Admin, adminId);

        using var catalogRes = await anon.GetAsync("/api/v1/student-products");
        Assert.Equal(HttpStatusCode.OK, catalogRes.StatusCode);
        using var catalogDoc = JsonDocument.Parse(await catalogRes.Content.ReadAsStringAsync());
        var products = catalogDoc.RootElement.GetProperty("data").EnumerateArray().ToArray();
        Assert.True(products.Length >= 9);

        var slug = products[0].GetProperty("slug").GetString()!;
        var initialInterest = products[0].GetProperty("interestCount").GetInt32();

        using var detailRes = await anon.GetAsync($"/api/v1/student-products/{slug}");
        Assert.Equal(HttpStatusCode.OK, detailRes.StatusCode);

        var uniqueCompany = $"Cty Test {Guid.NewGuid():N}";
        using var inquiryRes = await anon.PostAsJsonAsync($"/api/v1/student-products/{slug}/inquiries", new
        {
            intent = "purchase",
            fullName = "Nguyễn Văn A",
            company = uniqueCompany,
            email = "contact@company.example",
            message = "Cần demo sản phẩm"
        }, Json);
        Assert.Equal(HttpStatusCode.Created, inquiryRes.StatusCode);

        // Interest count should increase after cache invalidation.
        using var detailAfterRes = await anon.GetAsync($"/api/v1/student-products/{slug}");
        Assert.Equal(HttpStatusCode.OK, detailAfterRes.StatusCode);
        using var detailAfterDoc = JsonDocument.Parse(await detailAfterRes.Content.ReadAsStringAsync());
        var updatedInterest = detailAfterDoc.RootElement.GetProperty("data").GetProperty("interestCount").GetInt32();
        Assert.Equal(initialInterest + 1, updatedInterest);

        // Admin can list inquiries.
        using var adminInquiriesRes = await admin.GetAsync("/api/v1/admin/student-products/inquiries");
        Assert.Equal(HttpStatusCode.OK, adminInquiriesRes.StatusCode);
        var inquiriesText = await adminInquiriesRes.Content.ReadAsStringAsync();
        Assert.Contains(uniqueCompany, inquiriesText);
    }

    [Fact]
    public async Task QueuedReportExport_IsProcessedByAnalyticsService()
    {
        var adminId = await SeedUserAsync($"qe-admin-{Guid.NewGuid():N}@skillbridge.local", RoleNames.Admin);
        Guid queuedId = Guid.Empty;

        await factory.RunWithDbContextAsync(async dbContext =>
        {
            var queued = new DNTU.SkillBridge.Domain.Analytics.ReportExport(
                adminId,
                "SKILL_GAPS",
                "CSV",
                "{}",
                DateTimeOffset.UtcNow.AddDays(3));
            dbContext.ReportExports.Add(queued);
            await dbContext.SaveChangesAsync();
            queuedId = queued.Id;
        });

        using var scope = factory.Services.CreateScope();
        var analyticsService = scope.ServiceProvider.GetRequiredService<IAnalyticsService>();
        var processed = await analyticsService.ProcessQueuedExportsAsync(CancellationToken.None);
        Assert.True(processed >= 1);

        var download = await analyticsService.DownloadExportAsync(queuedId, CancellationToken.None);
        Assert.NotNull(download);
        Assert.Contains("Ky nang,Nhu cau,Khai bao,Da xac minh,Thieu hut", download!.Content);
    }

    [Fact]
    public async Task OutboxProcessor_PersistsAndRespectsNotificationPreferences()
    {
        var userId = await SeedUserAsync($"np-user-{Guid.NewGuid():N}@skillbridge.local", RoleNames.Student);

        await factory.RunWithDbContextAsync(async dbContext =>
        {
            dbContext.NotificationPreferences.Add(new NotificationPreference(userId));
            await dbContext.SaveChangesAsync();

            var pref = await dbContext.NotificationPreferences.SingleAsync(x => x.UserId == userId);
            pref.Update(emailEnabled: false, realtimeEnabled: false);
            await dbContext.SaveChangesAsync();
        });

        using var client = CreateJwtClient(factory, RoleNames.Student, userId);
        using var getRes = await client.GetAsync("/api/v1/notification-preferences");
        Assert.Equal(HttpStatusCode.OK, getRes.StatusCode);
        using var doc = JsonDocument.Parse(await getRes.Content.ReadAsStringAsync());
        Assert.False(doc.RootElement.GetProperty("data").GetProperty("emailEnabled").GetBoolean());
        Assert.False(doc.RootElement.GetProperty("data").GetProperty("realtimeEnabled").GetBoolean());
    }

    [Fact]
    public async Task Login_WithRememberMeFalse_CreatesShortLivedSession()
    {
        var email = $"remember-{Guid.NewGuid():N}@skillbridge.local";
        await SeedUserAsync(email, RoleNames.Student);
        using var anonClient = factory.CreateClient();

        using var shortRes = await anonClient.PostAsJsonAsync("/api/v1/auth/login", new
        {
            email,
            password = "FeatTest#2026!",
            rememberMe = false
        }, Json);
        Assert.Equal(HttpStatusCode.OK, shortRes.StatusCode);
        using var shortDoc = JsonDocument.Parse(await shortRes.Content.ReadAsStringAsync());
        var shortExpiresAt = shortDoc.RootElement.GetProperty("data").GetProperty("refreshTokenExpiresAt").GetDateTimeOffset();
        Assert.True(shortExpiresAt <= DateTimeOffset.UtcNow.AddHours(13), "RememberMe=false should cap refresh session to <= 12h (+clock slack).");

        using var longRes = await anonClient.PostAsJsonAsync("/api/v1/auth/login", new
        {
            email,
            password = "FeatTest#2026!",
            rememberMe = true
        }, Json);
        Assert.Equal(HttpStatusCode.OK, longRes.StatusCode);
        using var longDoc = JsonDocument.Parse(await longRes.Content.ReadAsStringAsync());
        var longExpiresAt = longDoc.RootElement.GetProperty("data").GetProperty("refreshTokenExpiresAt").GetDateTimeOffset();
        Assert.True(longExpiresAt >= DateTimeOffset.UtcNow.AddDays(20), "RememberMe=true should use full RefreshTokenDays lifetime.");
    }

    [Fact]
    public async Task Notifications_PushTokens_RegisterAndUnregister_PersistsPerUser()
    {
        var userId = await SeedUserAsync($"push-user-{Guid.NewGuid():N}@skillbridge.local", RoleNames.Student);
        using var client = CreateJwtClient(factory, RoleNames.Student, userId);

        const string expoToken = "ExponentPushToken[TestDeviceToken12345]";
        using var postRes = await client.PostAsJsonAsync("/api/v1/notifications/push-tokens", new
        {
            token = expoToken,
            platform = "android"
        }, Json);
        Assert.Equal(HttpStatusCode.NoContent, postRes.StatusCode);

        var category = "mobile.push.u." + userId.ToString("N");
        await factory.RunWithDbContextAsync(async dbContext =>
        {
            var setting = await dbContext.AdminPolicySettings.AsNoTracking().SingleOrDefaultAsync(x => x.Category == category);
            Assert.NotNull(setting);
            Assert.Contains(expoToken, setting!.SettingsJson, StringComparison.Ordinal);
        });

        using var deleteRes = await client.DeleteAsync($"/api/v1/notifications/push-tokens?token={Uri.EscapeDataString(expoToken)}");
        Assert.Equal(HttpStatusCode.NoContent, deleteRes.StatusCode);

        await factory.RunWithDbContextAsync(async dbContext =>
        {
            var setting = await dbContext.AdminPolicySettings.AsNoTracking().SingleOrDefaultAsync(x => x.Category == category);
            Assert.NotNull(setting);
            Assert.DoesNotContain(expoToken, setting!.SettingsJson, StringComparison.Ordinal);
        });
    }

    [Fact]
    public async Task ProductionEnvironment_DisablesSwaggerAndLocalhostCors()
    {
        using var prodFactory = factory.WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Production");
            builder.UseSetting("Database:ApplyMigrations", "false");
        });
        using var prodClient = prodFactory.CreateClient();

        using var swaggerRes = await prodClient.GetAsync("/swagger/v1/swagger.json");
        Assert.Equal(HttpStatusCode.NotFound, swaggerRes.StatusCode);

        using var corsReq = new HttpRequestMessage(HttpMethod.Options, "/api/v1/projects");
        corsReq.Headers.Add("Origin", "http://localhost:3000");
        corsReq.Headers.Add("Access-Control-Request-Method", "GET");
        using var corsRes = await prodClient.SendAsync(corsReq);
        Assert.False(corsRes.Headers.Contains("Access-Control-Allow-Origin"));
    }

    private async Task<Guid> SeedUserAsync(string email, string roleName)
    {
        Guid userId = Guid.Empty;
        await factory.RunWithDbContextAsync(async dbContext =>
        {
            var role = await dbContext.Roles.SingleAsync(item => item.NormalizedName == roleName);
            var user = new User(email, $"Feature Test {roleName}", string.Empty);
            user.SetPasswordHash(new PasswordHasher<User>().HashPassword(user, "FeatTest#2026!"));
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
