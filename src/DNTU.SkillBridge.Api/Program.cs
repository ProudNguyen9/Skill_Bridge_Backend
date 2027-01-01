using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.ResponseCompression;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Asp.Versioning;
using DNTU.SkillBridge.Api.Authentication;
using DNTU.SkillBridge.Application.Authentication;

using DNTU.SkillBridge.Api.Realtime;
using DNTU.SkillBridge.Infrastructure.Realtime;
using DNTU.SkillBridge.Application.Catalog;
using DNTU.SkillBridge.Application.Notifications;
using DNTU.SkillBridge.Application.Common.Options;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using DNTU.SkillBridge.Api.Security;
using DNTU.SkillBridge.Application.Common.Security;
using DNTU.SkillBridge.Infrastructure.Persistence.Seed;
using DNTU.SkillBridge.Api.Middleware;
using DNTU.SkillBridge.Infrastructure.Persistence;
using DNTU.SkillBridge.Infrastructure.Repositories;
using DNTU.SkillBridge.Domain.Identity;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Identity;
using Microsoft.IdentityModel.Tokens;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.OpenApi;

var builder = WebApplication.CreateBuilder(args);
builder.Logging.ClearProviders();
builder.Logging.AddConsole();
var envFile = Path.Combine(builder.Environment.ContentRootPath, ".env");
if (!File.Exists(envFile) && builder.Environment.IsDevelopment())
{
    envFile = Path.GetFullPath(Path.Combine(builder.Environment.ContentRootPath, "..", "..", ".env"));
}
if (File.Exists(envFile))
{
    var envSettings = DotNetEnv.Env.NoEnvVars().Load(envFile)
        .Where(entry => !string.IsNullOrWhiteSpace(entry.Value))
        .Select(entry => new KeyValuePair<string, string?>(entry.Key.Replace("__", ":"), entry.Value));
    builder.Configuration.AddInMemoryCollection(envSettings)
        .AddEnvironmentVariables()
        .AddCommandLine(args);
}

var fbEndpoint = builder.Configuration["FILEBASE_ENDPOINT"];
if (!string.IsNullOrWhiteSpace(fbEndpoint))
{
    var region = builder.Configuration["FILEBASE_REGION"];
    builder.Configuration["Storage:Enabled"] = "true";
    builder.Configuration["Storage:Provider"] = "Filebase";
    builder.Configuration["Storage:Endpoint"] = fbEndpoint;
    builder.Configuration["Storage:Region"] = string.IsNullOrWhiteSpace(region) || string.Equals(region, "auto", StringComparison.OrdinalIgnoreCase) ? "us-east-1" : region;
    builder.Configuration["Storage:Bucket"] = builder.Configuration["FILEBASE_BUCKET"] ?? "my-web-storage";
    builder.Configuration["Storage:AccessKey"] = builder.Configuration["FILEBASE_ACCESS_KEY"] ?? string.Empty;
    builder.Configuration["Storage:SecretKey"] = builder.Configuration["FILEBASE_SECRET_KEY"] ?? string.Empty;
    builder.Configuration["Storage:UsePathStyle"] = "true";
    builder.Configuration["Storage:UseSsl"] = "true";
}

// Keep SQL Server connection details as separate environment variables. Build the
// connection string here so credentials never need to live in one opaque env value.
var databaseHost = builder.Configuration["Database:Host"];
if (!string.IsNullOrWhiteSpace(databaseHost))
{
    var databasePort = builder.Configuration["Database:Port"];
    var connectionString = new SqlConnectionStringBuilder
    {
        DataSource = string.IsNullOrWhiteSpace(databasePort)
            ? databaseHost
            : $"{databaseHost},{databasePort}",
        InitialCatalog = builder.Configuration["Database:Name"] ?? string.Empty,
        UserID = builder.Configuration["Database:Username"] ?? string.Empty,
        Password = builder.Configuration["Database:Password"] ?? string.Empty,
        Encrypt = !bool.TryParse(builder.Configuration["Database:Encrypt"], out var encrypt) || encrypt,
        TrustServerCertificate = bool.TryParse(
            builder.Configuration["Database:TrustServerCertificate"], out var trustServerCertificate)
            && trustServerCertificate,
        ConnectTimeout = int.TryParse(builder.Configuration["Database:ConnectTimeout"], out var connectTimeout)
            ? connectTimeout
            : 15
    }.ConnectionString;

    builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
    {
        ["ConnectionStrings:Default"] = connectionString
    });
}

builder.Services
    .AddOptions<AppOptions>()
    .BindConfiguration(AppOptions.SectionName)
    .ValidateDataAnnotations()
    .ValidateOnStart();

builder.Services
    .AddOptions<JwtOptions>()
    .BindConfiguration(JwtOptions.SectionName)
    .ValidateDataAnnotations()
    .ValidateOnStart();

builder.Services
    .AddOptions<CorsOptions>()
    .BindConfiguration(CorsOptions.SectionName)
    .ValidateDataAnnotations()
    .ValidateOnStart();

const string CorsPolicyName = "AllowFrontend";

var isDevOrTestEnv = builder.Environment.IsDevelopment() || builder.Environment.IsEnvironment("Test");
var defaultAllowedOrigins = isDevOrTestEnv
    ? new[]
    {
        "http://localhost:5017",
        "http://localhost:5173",
        "http://localhost:3000"
    }
    : Array.Empty<string>();

var configuredOrigins = builder.Configuration
    .GetSection(CorsOptions.SectionName)
    .Get<CorsOptions>()?.AllowedOrigins ?? [];

var allowLocalhostInProduction = builder.Configuration.GetValue<bool>("Cors:AllowLocalhostInProduction");
var effectiveOrigins = defaultAllowedOrigins
    .Union(configuredOrigins, StringComparer.OrdinalIgnoreCase)
    .Where(origin =>
    {
        if (isDevOrTestEnv || allowLocalhostInProduction) return true;
        if (!Uri.TryCreate(origin, UriKind.Absolute, out var uri)) return false;
        return !uri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
            && !uri.Host.Equals("127.0.0.1", StringComparison.OrdinalIgnoreCase)
            && !uri.Host.Equals("::1", StringComparison.OrdinalIgnoreCase);
    })
    .ToArray();

if (effectiveOrigins.Length == 0)
{
    var frontendBaseUrl = builder.Configuration["App:FrontendBaseUrl"];
    if (Uri.TryCreate(frontendBaseUrl, UriKind.Absolute, out var frontendUri) &&
        (isDevOrTestEnv || (!frontendUri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase) && !frontendUri.Host.Equals("127.0.0.1", StringComparison.OrdinalIgnoreCase))))
    {
        effectiveOrigins = [frontendUri.GetLeftPart(UriPartial.Authority)];
    }
}

builder.Services.AddCors(options =>
{
    options.AddPolicy(CorsPolicyName, policy =>
    {
        if (effectiveOrigins.Length > 0)
        {
            policy.WithOrigins(effectiveOrigins)
                  .AllowAnyHeader()
                  .AllowAnyMethod()
                  .AllowCredentials();
        }
    });
});

builder.Services
    .AddOptions<StorageOptions>()
    .BindConfiguration(StorageOptions.SectionName)
    .ValidateDataAnnotations()
    .ValidateOnStart();

builder.Services
    .AddOptions<EmailOptions>()
    .BindConfiguration(EmailOptions.SectionName)
    .ValidateDataAnnotations()
    .ValidateOnStart();

builder.Services
    .AddOptions<GoogleCalendarOptions>()
    .BindConfiguration(GoogleCalendarOptions.SectionName)
    .ValidateOnStart();

builder.Services
    .AddOptions<PaymentOptions>()
    .BindConfiguration(PaymentOptions.SectionName)
    .ValidateDataAnnotations()
    .ValidateOnStart();

builder.Services
    .AddOptions<SePayOptions>()
    .BindConfiguration(SePayOptions.SectionName)
    .ValidateDataAnnotations()
    .ValidateOnStart();

builder.Services
    .AddOptions<RedisOptions>()
    .BindConfiguration(RedisOptions.SectionName)
    .ValidateDataAnnotations()
    .ValidateOnStart();

builder.Services
.AddOptions<QuartzOptions>()
.BindConfiguration(QuartzOptions.SectionName)
.ValidateDataAnnotations()
.ValidateOnStart();

builder.Services
    .AddOptions<CatalogOptions>()
    .BindConfiguration(CatalogOptions.SectionName)
    .ValidateOnStart();

builder.Services.AddSingleton<IValidateOptions<AppOptions>, AppOptionsValidator>();
builder.Services.AddSingleton<IValidateOptions<JwtOptions>, AppOptionsValidator>();
builder.Services.AddSingleton<IValidateOptions<CorsOptions>, AppOptionsValidator>();
builder.Services.AddSingleton<IValidateOptions<StorageOptions>, AppOptionsValidator>();
builder.Services.AddSingleton<IValidateOptions<EmailOptions>, AppOptionsValidator>();
builder.Services.AddSingleton<IValidateOptions<PaymentOptions>, AppOptionsValidator>();
builder.Services.AddSingleton<IValidateOptions<SePayOptions>, AppOptionsValidator>();
builder.Services.AddSingleton<IValidateOptions<RedisOptions>, AppOptionsValidator>();
builder.Services.AddSingleton<IValidateOptions<CatalogOptions>, AppOptionsValidator>();

builder.Services.AddPersistence(builder.Configuration);
builder.Services.AddHealthChecks().AddDbContextCheck<AppDbContext>("sqlserver");
builder.Services.AddHttpContextAccessor();
builder.Services.AddSingleton<ISignedMediaUrlService, SignedMediaUrlService>();
builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
});
builder.Services.AddScoped<ICurrentUser, HttpCurrentUser>();
builder.Services.AddScoped<IAuthService, AuthService>();
builder.Services.Configure<GoogleAuthOptions>(builder.Configuration.GetSection(GoogleAuthOptions.SectionName));
builder.Services
    .AddOptions<AuthenticationOptions>()
    .BindConfiguration(AuthenticationOptions.SectionName)
    .PostConfigure(options =>
    {
        if (!builder.Environment.IsDevelopment())
        {
            options.SeedTestAccounts = false;
            options.AllowDevGoogleToken = false;
        }
        if (!builder.Environment.IsDevelopment() && !builder.Environment.IsEnvironment("Test"))
        {
            options.AllowLocalTestDomain = false;
        }
    });
builder.Services.AddScoped<ICatalogService, CatalogService>();
builder.Services.AddScoped<DNTU.SkillBridge.Application.Students.IStudentService, DNTU.SkillBridge.Application.Students.StudentService>();
builder.Services.AddScoped<DNTU.SkillBridge.Application.Companies.ICompanyService, DNTU.SkillBridge.Application.Companies.CompanyService>();
builder.Services.AddScoped<DNTU.SkillBridge.Application.Lecturers.ILecturerService, DNTU.SkillBridge.Application.Lecturers.LecturerService>();
builder.Services.AddScoped<DNTU.SkillBridge.Application.Projects.IProjectService, DNTU.SkillBridge.Application.Projects.ProjectService>();
builder.Services.AddScoped<DNTU.SkillBridge.Application.Projects.IProjectWorkflowService, DNTU.SkillBridge.Application.Projects.ProjectWorkflowService>();
builder.Services.AddScoped<DNTU.SkillBridge.Application.Projects.IProjectApprovalService, DNTU.SkillBridge.Application.Projects.ProjectApprovalService>();
builder.Services.AddScoped<DNTU.SkillBridge.Application.Projects.IProjectSearchService, DNTU.SkillBridge.Application.Projects.ProjectSearchService>();
builder.Services.AddScoped<DNTU.SkillBridge.Application.Projects.IProjectTeamService, DNTU.SkillBridge.Application.Projects.ProjectTeamService>();
builder.Services.AddScoped<DNTU.SkillBridge.Application.Projects.IProjectCompletionService, DNTU.SkillBridge.Application.Projects.ProjectCompletionService>();
builder.Services.AddScoped<DNTU.SkillBridge.Application.Students.ISavedProjectService, DNTU.SkillBridge.Application.Students.SavedProjectService>();
builder.Services.AddScoped<DNTU.SkillBridge.Application.Students.IPortfolioService, DNTU.SkillBridge.Application.Students.PortfolioService>();
builder.Services.AddScoped<DNTU.SkillBridge.Application.Applications.IApplicationService, DNTU.SkillBridge.Application.Applications.ApplicationService>();
builder.Services.AddScoped<DNTU.SkillBridge.Application.Teams.ITeamService, DNTU.SkillBridge.Application.Teams.TeamService>();
builder.Services.AddScoped<DNTU.SkillBridge.Application.Commitments.ICommitmentService, DNTU.SkillBridge.Application.Commitments.CommitmentService>();
builder.Services.AddScoped<DNTU.SkillBridge.Application.Workspaces.IProjectAccessService, DNTU.SkillBridge.Application.Workspaces.ProjectAccessService>();
builder.Services.AddScoped<DNTU.SkillBridge.Application.Workspaces.IProjectActivityWriter, DNTU.SkillBridge.Infrastructure.Repositories.ProjectActivityWriter>();
builder.Services.AddScoped<DNTU.SkillBridge.Application.Workspaces.IWorkspaceService, DNTU.SkillBridge.Application.Workspaces.WorkspaceService>();
builder.Services.AddScoped<DNTU.SkillBridge.Application.Workspaces.IDashboardService, DNTU.SkillBridge.Application.Workspaces.DashboardService>();
builder.Services.AddScoped<DNTU.SkillBridge.Application.Workspaces.IProjectTaskService, DNTU.SkillBridge.Application.Workspaces.ProjectTaskService>();
builder.Services.AddScoped<DNTU.SkillBridge.Application.Workspaces.ITaskCollaborationService, DNTU.SkillBridge.Application.Workspaces.TaskCollaborationService>();
builder.Services.AddScoped<DNTU.SkillBridge.Application.Files.IFileService, DNTU.SkillBridge.Application.Files.FileService>();
builder.Services.AddScoped<DNTU.SkillBridge.Application.Files.IFileExpirationService>(provider => provider.GetRequiredService<DNTU.SkillBridge.Application.Files.IFileService>() as DNTU.SkillBridge.Application.Files.IFileExpirationService ?? throw new InvalidOperationException("File service must implement file expiration."));
builder.Services.AddScoped<DNTU.SkillBridge.Application.Milestones.IMilestoneService, DNTU.SkillBridge.Application.Milestones.MilestoneService>();
builder.Services.AddScoped<DNTU.SkillBridge.Application.Meetings.IMeetingService, DNTU.SkillBridge.Application.Meetings.MeetingService>();
builder.Services.AddScoped<DNTU.SkillBridge.Application.Submissions.ISubmissionService, DNTU.SkillBridge.Application.Submissions.SubmissionService>();
builder.Services.AddScoped<DNTU.SkillBridge.Application.Submissions.ITechnicalReviewService, DNTU.SkillBridge.Application.Submissions.TechnicalReviewService>();
builder.Services.AddScoped<DNTU.SkillBridge.Application.Submissions.IBusinessReviewService, DNTU.SkillBridge.Application.Submissions.BusinessReviewService>();
builder.Services.AddScoped<DNTU.SkillBridge.Application.Academics.IAcademicService, DNTU.SkillBridge.Application.Academics.AcademicService>();
builder.Services.AddScoped<DNTU.SkillBridge.Application.Academics.IAcademicEvaluationService, DNTU.SkillBridge.Application.Academics.AcademicEvaluationService>();
builder.Services.AddHttpClient<DNTU.SkillBridge.Application.SePay.ISePayApiClient, DNTU.SkillBridge.Infrastructure.Integrations.SePayUserApiClient>(client =>
{
    client.Timeout = TimeSpan.FromSeconds(12);
});
builder.Services.AddScoped<DNTU.SkillBridge.Application.Payments.IPaymentService, DNTU.SkillBridge.Application.Payments.PaymentService>();
builder.Services.AddScoped<DNTU.SkillBridge.Application.Showcase.Services.IShowcaseService, DNTU.SkillBridge.Application.Showcase.Services.ShowcaseService>();
builder.Services.AddScoped<DNTU.SkillBridge.Application.SePay.ISePayService, DNTU.SkillBridge.Application.SePay.SePayService>();
builder.Services.AddScoped<DNTU.SkillBridge.Application.Administration.IAdminGovernanceService, DNTU.SkillBridge.Application.Administration.AdminGovernanceService>();
builder.Services.AddScoped<DNTU.SkillBridge.Application.Administration.IAdminVerificationService, DNTU.SkillBridge.Application.Administration.AdminVerificationService>();
builder.Services.AddScoped<DNTU.SkillBridge.Application.Catalog.IAdminCatalogService, DNTU.SkillBridge.Application.Catalog.AdminCatalogService>();
builder.Services.AddScoped<DNTU.SkillBridge.Application.News.INewsService, DNTU.SkillBridge.Application.News.NewsService>();
builder.Services.AddScoped<DNTU.SkillBridge.Application.Analytics.IAnalyticsService, DNTU.SkillBridge.Application.Analytics.AnalyticsService>();
builder.Services.AddScoped<INotificationService, NotificationService>();
builder.Services.AddScoped<NotificationWriter>();
builder.Services.AddScoped<INotificationWriter>(provider => provider.GetRequiredService<NotificationWriter>());
builder.Services.AddScoped<IOutboxEnqueuer>(provider => provider.GetRequiredService<NotificationWriter>());
builder.Services.AddScoped<DNTU.SkillBridge.Application.Chat.IChatService, DNTU.SkillBridge.Application.Chat.Services.ChatService>();
builder.Services.AddScoped<DNTU.SkillBridge.Application.Chat.IChatModerationService, DNTU.SkillBridge.Application.Chat.Services.ChatModerationService>();
builder.Services.AddScoped<DNTU.SkillBridge.Application.Social.ISocialService, DNTU.SkillBridge.Application.Social.Services.SocialService>();
builder.Services.AddScoped<DNTU.SkillBridge.Application.Chat.IChatRealtimeNotifier, DNTU.SkillBridge.Api.Realtime.ChatRealtimeNotifier>();
builder.Services.AddSingleton<DNTU.SkillBridge.Application.Chat.IChatPresenceTracker, DNTU.SkillBridge.Api.Realtime.ChatPresenceTracker>();
builder.Services.AddHttpClient(DNTU.SkillBridge.Infrastructure.AiAssistant.MultiProviderLlmGateway.HttpClientName);
builder.Services.AddScoped<DNTU.SkillBridge.Application.AiAssistant.Services.AiDomainGuardrailService>();
builder.Services.AddScoped<DNTU.SkillBridge.Application.AiAssistant.Services.IAdminAiAssistantService, DNTU.SkillBridge.Application.AiAssistant.Services.AdminAiAssistantService>();
builder.Services.AddScoped<DNTU.SkillBridge.Application.AiAssistant.Services.IAiOrchestratorService, DNTU.SkillBridge.Application.AiAssistant.Services.AiOrchestratorService>();
builder.Services.AddScoped<DNTU.SkillBridge.Application.AiAssistant.Tools.IAiTool, DNTU.SkillBridge.Application.AiAssistant.Tools.SearchOpenProjectsPublicTool>();
builder.Services.AddScoped<DNTU.SkillBridge.Application.AiAssistant.Tools.IAiTool, DNTU.SkillBridge.Application.AiAssistant.Tools.GetPublicProjectDetailsTool>();
builder.Services.AddScoped<DNTU.SkillBridge.Application.AiAssistant.Tools.IAiTool, DNTU.SkillBridge.Application.AiAssistant.Tools.ListCatalogTaxonomyTool>();
builder.Services.AddScoped<DNTU.SkillBridge.Application.AiAssistant.Tools.IAiTool, DNTU.SkillBridge.Application.AiAssistant.Tools.NavigateAndSpotlightUiTool>();
builder.Services.AddScoped<DNTU.SkillBridge.Application.AiAssistant.Tools.IAiTool, DNTU.SkillBridge.Application.AiAssistant.Tools.PrefillUiFormTool>();
builder.Services.AddScoped<DNTU.SkillBridge.Application.AiAssistant.Tools.IAiTool, DNTU.SkillBridge.Application.AiAssistant.Tools.SummarizeNotificationsTool>();
builder.Services.AddScoped<DNTU.SkillBridge.Application.AiAssistant.Tools.IAiTool, DNTU.SkillBridge.Application.AiAssistant.Tools.ManageNotificationsAndRemindersTool>();
builder.Services.AddScoped<DNTU.SkillBridge.Application.AiAssistant.Tools.IAiTool, DNTU.SkillBridge.Application.AiAssistant.Tools.GetStudentDashboardInsightsTool>();
builder.Services.AddScoped<DNTU.SkillBridge.Application.AiAssistant.Tools.IAiTool, DNTU.SkillBridge.Application.AiAssistant.Tools.AnalyzeSkillMatchAndTeammatesTool>();
builder.Services.AddScoped<DNTU.SkillBridge.Application.AiAssistant.Tools.IAiTool, DNTU.SkillBridge.Application.AiAssistant.Tools.MockInterviewAndApplicationCoachTool>();
builder.Services.AddScoped<DNTU.SkillBridge.Application.AiAssistant.Tools.IAiTool, DNTU.SkillBridge.Application.AiAssistant.Tools.CheckSubmissionRubricReadinessTool>();
builder.Services.AddScoped<DNTU.SkillBridge.Application.AiAssistant.Tools.IAiTool, DNTU.SkillBridge.Application.AiAssistant.Tools.DraftSkillPassportStoryTool>();
builder.Services.AddScoped<DNTU.SkillBridge.Application.AiAssistant.Tools.IAiTool, DNTU.SkillBridge.Application.AiAssistant.Tools.ToggleSaveProjectTool>();
builder.Services.AddScoped<DNTU.SkillBridge.Application.AiAssistant.Tools.IAiTool, DNTU.SkillBridge.Application.AiAssistant.Tools.ManageKanbanTaskTool>();
builder.Services.AddScoped<DNTU.SkillBridge.Application.AiAssistant.Tools.IAiTool, DNTU.SkillBridge.Application.AiAssistant.Tools.RespondTeamInvitationTool>();
builder.Services.AddScoped<DNTU.SkillBridge.Application.AiAssistant.Tools.IAiTool, DNTU.SkillBridge.Application.AiAssistant.Tools.GetCompanyInsightsTool>();
builder.Services.AddScoped<DNTU.SkillBridge.Application.AiAssistant.Tools.IAiTool, DNTU.SkillBridge.Application.AiAssistant.Tools.ArchitectProjectDraftTool>();
builder.Services.AddScoped<DNTU.SkillBridge.Application.AiAssistant.Tools.IAiTool, DNTU.SkillBridge.Application.AiAssistant.Tools.MeetingMinutesToKanbanTool>();
builder.Services.AddScoped<DNTU.SkillBridge.Application.AiAssistant.Tools.IAiTool, DNTU.SkillBridge.Application.AiAssistant.Tools.ScheduleProjectMeetingTool>();
builder.Services.AddScoped<DNTU.SkillBridge.Application.AiAssistant.Tools.IAiTool, DNTU.SkillBridge.Application.AiAssistant.Tools.GetLecturerInsightsAndGradingTool>();
builder.Services.AddScoped<DNTU.SkillBridge.Application.AiAssistant.Tools.IAiTool, DNTU.SkillBridge.Application.AiAssistant.Tools.DecideProjectApprovalTool>();
builder.Services.AddScoped<DNTU.SkillBridge.Application.AiAssistant.Tools.IAiTool, DNTU.SkillBridge.Application.AiAssistant.Tools.DecideCompanyApplicationTool>();
builder.Services.AddScoped<DNTU.SkillBridge.Application.AiAssistant.Tools.IAiTool, DNTU.SkillBridge.Application.AiAssistant.Tools.GetAdminPlatformInsightsTool>();
builder.Services.AddScoped<DNTU.SkillBridge.Application.AiAssistant.Tools.IAiTool, DNTU.SkillBridge.Application.AiAssistant.Tools.AdminVerifyPartnerOrLecturerTool>();
builder.Services.AddScoped<DNTU.SkillBridge.Application.AiAssistant.Tools.IAiTool, DNTU.SkillBridge.Application.AiAssistant.Tools.AdminBroadcastAnnouncementTool>();
builder.Services.AddScoped<DNTU.SkillBridge.Application.AiAssistant.Tools.IAiTool, DNTU.SkillBridge.Application.AiAssistant.Tools.UiReadPageTool>();
builder.Services.AddScoped<DNTU.SkillBridge.Application.AiAssistant.Tools.IAiTool, DNTU.SkillBridge.Application.AiAssistant.Tools.UiClickTool>();
builder.Services.AddScoped<DNTU.SkillBridge.Application.AiAssistant.Tools.IAiTool, DNTU.SkillBridge.Application.AiAssistant.Tools.UiTypeTool>();
builder.Services.AddScoped<DNTU.SkillBridge.Application.AiAssistant.Tools.IAiTool, DNTU.SkillBridge.Application.AiAssistant.Tools.UiSelectTool>();
builder.Services.AddScoped<DNTU.SkillBridge.Application.AiAssistant.Tools.IAiTool, DNTU.SkillBridge.Application.AiAssistant.Tools.UiPressKeyTool>();
builder.Services.AddScoped<DNTU.SkillBridge.Application.AiAssistant.Tools.IAiTool, DNTU.SkillBridge.Application.AiAssistant.Tools.UiScrollTool>();
builder.Services.AddScoped<DNTU.SkillBridge.Application.AiAssistant.Tools.IAiTool, DNTU.SkillBridge.Application.AiAssistant.Tools.UiNavigateTool>();
builder.Services.AddScoped<DNTU.SkillBridge.Application.AiAssistant.Tools.IAiTool, DNTU.SkillBridge.Application.AiAssistant.Tools.UiDragTool>();
builder.Services.AddScoped<DNTU.SkillBridge.Application.AiAssistant.Tools.IAiTool, DNTU.SkillBridge.Application.AiAssistant.Tools.IotReadTool>();
builder.Services.AddScoped<DNTU.SkillBridge.Application.AiAssistant.Tools.IAiTool, DNTU.SkillBridge.Application.AiAssistant.Tools.IotCatalogTool>();
builder.Services.AddScoped<DNTU.SkillBridge.Application.AiAssistant.Tools.IAiTool, DNTU.SkillBridge.Application.AiAssistant.Tools.IotCircuitTool>();
builder.Services.AddScoped<DNTU.SkillBridge.Application.AiAssistant.Tools.IAiTool, DNTU.SkillBridge.Application.AiAssistant.Tools.IotModelTool>();
builder.Services.AddScoped<DNTU.SkillBridge.Application.AiAssistant.Tools.IAiTool, DNTU.SkillBridge.Application.AiAssistant.Tools.IotCodeTool>();
builder.Services.AddScoped<DNTU.SkillBridge.Application.AiAssistant.Tools.IAiTool, DNTU.SkillBridge.Application.AiAssistant.Tools.IotSimTool>();
builder.Services.AddScoped<DNTU.SkillBridge.Application.AiAssistant.Tools.IAiTool, DNTU.SkillBridge.Application.AiAssistant.Tools.IotInteractTool>();
builder.Services.AddScoped<DNTU.SkillBridge.Application.AiAssistant.Tools.IAiTool, DNTU.SkillBridge.Application.AiAssistant.Tools.NetReadTool>();
builder.Services.AddScoped<DNTU.SkillBridge.Application.AiAssistant.Tools.IAiTool, DNTU.SkillBridge.Application.AiAssistant.Tools.NetCatalogTool>();
builder.Services.AddScoped<DNTU.SkillBridge.Application.AiAssistant.Tools.IAiTool, DNTU.SkillBridge.Application.AiAssistant.Tools.NetHardwareTool>();
builder.Services.AddScoped<DNTU.SkillBridge.Application.AiAssistant.Tools.IAiTool, DNTU.SkillBridge.Application.AiAssistant.Tools.NetTopologyTool>();
builder.Services.AddScoped<DNTU.SkillBridge.Application.AiAssistant.Tools.IAiTool, DNTU.SkillBridge.Application.AiAssistant.Tools.NetCliTool>();
builder.Services.AddScoped<DNTU.SkillBridge.Application.AiAssistant.Tools.IAiTool, DNTU.SkillBridge.Application.AiAssistant.Tools.NetDesktopTool>();
builder.Services.AddScoped<DNTU.SkillBridge.Application.AiAssistant.Tools.IAiTool, DNTU.SkillBridge.Application.AiAssistant.Tools.NetPhysical3dTool>();
builder.Services.AddScoped<DNTU.SkillBridge.Application.AiAssistant.Tools.IAiTool, DNTU.SkillBridge.Application.AiAssistant.Tools.NetSimTool>();
builder.Services.AddScoped<DNTU.SkillBridge.Application.AiAssistant.Tools.IAiTool, DNTU.SkillBridge.Application.AiAssistant.Tools.TwReadProjectContextTool>();
builder.Services.AddScoped<DNTU.SkillBridge.Application.AiAssistant.Tools.IAiTool, DNTU.SkillBridge.Application.AiAssistant.Tools.TwCommitPlanTool>();
builder.Services.AddScoped<DNTU.SkillBridge.Application.AiAssistant.Tools.IAiTool, DNTU.SkillBridge.Application.AiAssistant.Tools.TwScheduleMeetingTool>();
builder.Services.AddHttpClient("ExpoPush", client =>
{
    client.Timeout = TimeSpan.FromSeconds(5);
});
builder.Services.AddHostedService<OutboxProcessor>();
builder.Services.AddHostedService<DNTU.SkillBridge.Infrastructure.Files.FileCleanupService>();
builder.Services.AddHostedService<DNTU.SkillBridge.Infrastructure.Analytics.ReportExportWorker>();
var redisOptions = builder.Configuration.GetSection(RedisOptions.SectionName).Get<RedisOptions>() ?? new RedisOptions();
if (redisOptions.Enabled && !string.IsNullOrWhiteSpace(redisOptions.ConnectionString))
{
    builder.Services.AddStackExchangeRedisCache(options =>
    {
        options.Configuration = redisOptions.ConnectionString;
        options.InstanceName = "skillbridge:";
    });
}
else
{
    builder.Services.AddDistributedMemoryCache();
}
builder.Services.AddSignalR();
builder.Services.AddScoped<DNTU.SkillBridge.Application.Workspaces.IProjectRealtimeNotifier, DNTU.SkillBridge.Api.Realtime.ProjectRealtimeNotifier>();
builder.Services.AddHttpClient(nameof(DNTU.SkillBridge.Api.Files.S3CompatibleFileStorage));
var storageOptions = builder.Configuration.GetSection(StorageOptions.SectionName).Get<StorageOptions>() ?? new StorageOptions();
if (storageOptions.Enabled && (string.Equals(storageOptions.Provider, "MinIO", StringComparison.OrdinalIgnoreCase) || string.Equals(storageOptions.Provider, "S3", StringComparison.OrdinalIgnoreCase) || string.Equals(storageOptions.Provider, "Filebase", StringComparison.OrdinalIgnoreCase)) && !string.IsNullOrWhiteSpace(storageOptions.Endpoint))
{
    builder.Services.AddSingleton<DNTU.SkillBridge.Application.Files.IFileStorage, DNTU.SkillBridge.Api.Files.S3CompatibleFileStorage>();
}
else
{
    builder.Services.AddSingleton<DNTU.SkillBridge.Application.Files.IFileStorage, DNTU.SkillBridge.Infrastructure.Files.LocalStorageFileStorage>();
}
builder.Services.AddHttpClient<IAccountEmailSender, ResendAccountEmailSender>();
builder.Services.AddHttpClient<DNTU.SkillBridge.Application.Notifications.IMeetingReminderEmailSender, ResendMeetingEmailSender>();
builder.Services.AddHttpClient<DNTU.SkillBridge.Application.Integrations.IGoogleMeetLinkService, DNTU.SkillBridge.Infrastructure.Integrations.GoogleCalendarService>();
builder.Services.AddScoped<Microsoft.AspNetCore.Identity.IPasswordHasher<DNTU.SkillBridge.Domain.Identity.User>, Microsoft.AspNetCore.Identity.PasswordHasher<DNTU.SkillBridge.Domain.Identity.User>>();

var jwtOptions = builder.Configuration.GetSection(JwtOptions.SectionName).Get<JwtOptions>()
    ?? throw new InvalidOperationException("Jwt configuration is required.");
builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidIssuer = jwtOptions.Issuer,
            ValidateAudience = true,
            ValidAudience = jwtOptions.Audience,
            ValidateIssuerSigningKey = true,
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtOptions.SigningKey)),
            ValidateLifetime = true,
            ClockSkew = TimeSpan.Zero,
            NameClaimType = System.Security.Claims.ClaimTypes.NameIdentifier,
            RoleClaimType = System.Security.Claims.ClaimTypes.Role
        };
        options.Events = new JwtBearerEvents
        {
            OnMessageReceived = context =>
            {
                var accessToken = context.Request.Query["access_token"];
                if (!string.IsNullOrEmpty(accessToken) && context.HttpContext.Request.Path.StartsWithSegments("/hubs")) context.Token = accessToken;
                return Task.CompletedTask;
            }
        };
    });
builder.Services.AddSingleton<Microsoft.AspNetCore.Authorization.IAuthorizationHandler, DNTU.SkillBridge.Api.Security.PermissionAuthorizationHandler>();
builder.Services.AddAuthorization(options =>
{
    // Sinh policy cho từng permission: "permission:<tên>" — dùng với [Authorize(Policy = ...)].
    // PermissionAuthorizationHandler kiểm tra claim "permission" trong JWT (SUPER_ADMIN luôn pass).
    foreach (var permissionName in DNTU.SkillBridge.Domain.Identity.PermissionNames.All)
    {
        options.AddPolicy(DNTU.SkillBridge.Api.Security.AuthorizationPolicies.For(permissionName), policy =>
        {
            policy.RequireAuthenticatedUser();
            policy.AddRequirements(new DNTU.SkillBridge.Api.Security.PermissionRequirement(permissionName));
        });
    }
});
builder.Services.AddRateLimiter(options =>
{
    var disableRateLimitForTests = builder.Environment.IsEnvironment("Test")
        && builder.Configuration.GetValue<bool>("RateLimiting:DisableForTests");

    RateLimitPartition<string> CreateIpFixedWindow(HttpContext context, int permitLimit) =>
        disableRateLimitForTests
            ? RateLimitPartition.GetNoLimiter("test")
            : RateLimitPartition.GetFixedWindowLimiter(
                context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                _ => new FixedWindowRateLimiterOptions { PermitLimit = permitLimit, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 });

    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.OnRejected = async (context, cancellationToken) =>
    {
        context.HttpContext.Response.ContentType = "application/problem+json";
        await context.HttpContext.Response.WriteAsJsonAsync(new ProblemDetails
        {
            Status = StatusCodes.Status429TooManyRequests,
            Title = "Too many requests.",
            Type = "https://tools.ietf.org/html/rfc9110#section-15.5.9"
        }, cancellationToken);
    };
    options.AddPolicy("login", context => CreateIpFixedWindow(context, 10));
    options.AddPolicy("register", context => CreateIpFixedWindow(context, 5));
    options.AddPolicy("verify-email", context => CreateIpFixedWindow(context, 5));
    options.AddPolicy("resend-verification", context => CreateIpFixedWindow(context, 3));
    options.AddPolicy("password-recovery", context => CreateIpFixedWindow(context, 5));
    options.AddPolicy("ai-attachment", context =>
    {
        if (disableRateLimitForTests)
        {
            return RateLimitPartition.GetNoLimiter("test");
        }

        var userId = context.User?.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
        var key = userId is not null
            ? $"user:{userId}"
            : $"ip:{context.Connection.RemoteIpAddress?.ToString() ?? "unknown"}";
        var limit = userId is not null ? 10 : 5;
        return RateLimitPartition.GetFixedWindowLimiter(
            key,
            _ => new FixedWindowRateLimiterOptions { PermitLimit = limit, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 });
    });
    // Chat: tối đa 30 tin nhắn/phút cho mỗi người dùng (chống spam tự động).
    options.AddPolicy("chat-send", context => RateLimitPartition.GetFixedWindowLimiter(
        context.User?.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value ?? context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 30, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
    // AI Guest Mode: tối đa 15 lượt/phút mỗi IP để chống lạm dụng ở trang công khai.
    options.AddPolicy("ai-guest", context => RateLimitPartition.GetFixedWindowLimiter(
        context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 15, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
    // AI Agent Step: tối đa 60 bước tiếp diễn/phút mỗi người dùng khi tự thao tác giao diện.
    options.AddPolicy("ai-agent-step", context => RateLimitPartition.GetFixedWindowLimiter(
        context.User?.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value ?? context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 60, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
});

builder.Services.AddResponseCompression(options =>
{
    options.EnableForHttps = true;
    options.Providers.Add<BrotliCompressionProvider>();
    options.Providers.Add<GzipCompressionProvider>();
    // Không nén SSE stream của AI Assistant để tránh buffer response theo chunk.
    options.MimeTypes = ResponseCompressionDefaults.MimeTypes
        .Where(mime => !string.Equals(mime, "text/event-stream", StringComparison.OrdinalIgnoreCase))
        .Concat(["application/problem+json", "image/svg+xml"]);
});
builder.Services.Configure<BrotliCompressionProviderOptions>(options =>
{
    options.Level = CompressionLevel.Fastest;
});
builder.Services.Configure<GzipCompressionProviderOptions>(options =>
{
    options.Level = CompressionLevel.Fastest;
});

builder.Services.AddControllers()
    .AddJsonOptions(options =>
    {
        options.JsonSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
        options.JsonSerializerOptions.DictionaryKeyPolicy = JsonNamingPolicy.CamelCase;
        options.JsonSerializerOptions.Converters.Add(new System.Text.Json.Serialization.JsonStringEnumConverter());
    });

builder.Services.AddApiVersioning(options =>
{
    options.DefaultApiVersion = new ApiVersion(1.0);
    options.AssumeDefaultVersionWhenUnspecified = true;
    options.ReportApiVersions = true;
});

builder.Services.AddProblemDetails(options =>
{
    options.CustomizeProblemDetails = context =>
    {
        context.ProblemDetails.Extensions["traceId"] = context.HttpContext.TraceIdentifier;
    };
});

builder.Services.AddOpenApi();
builder.Services.AddSwaggerGen(options =>
{
    options.SwaggerDoc("v1", new OpenApiInfo
    {
        Title = "DNTU SkillBridge API",
        Version = "v1",
        Description = "Version 1 of the DNTU SkillBridge HTTP API."
    });
    options.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
    {
        Name = "Authorization",
        Type = SecuritySchemeType.Http,
        Scheme = "bearer",
        BearerFormat = "JWT",
        In = ParameterLocation.Header,
        Description = "Enter a valid JWT access token."
    });
    options.AddSecurityRequirement(document => new OpenApiSecurityRequirement
    {
        [new OpenApiSecuritySchemeReference("Bearer", document)] = []
    });
    options.DocumentFilter<SwaggerTagDescriptionsDocumentFilter>();
});

var app = builder.Build();

using (var scope = app.Services.CreateScope())
{
    var dbContext = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    if (builder.Configuration.GetValue<bool?>("Database:ApplyMigrations") ?? true)
    {
        var pending = (await dbContext.Database.GetPendingMigrationsAsync()).ToList();
        if (pending.Count > 0)
        {
            app.Logger.LogInformation("Applying {Count} pending EF Core migration(s)...", pending.Count);
            await dbContext.Database.MigrateAsync();
        }
    }
    await IdentitySeed.SeedAsync(dbContext, CancellationToken.None);
    var authSeedOptions = scope.ServiceProvider.GetRequiredService<IOptions<AuthenticationOptions>>().Value;
    if (app.Environment.IsDevelopment() && authSeedOptions.SeedTestAccounts)
    {
        if (IsLocalDatabaseConnection(dbContext.Database.GetConnectionString()))
        {
            await DevelopmentTestAccountSeed.SeedAsync(
                dbContext,
                scope.ServiceProvider.GetRequiredService<IPasswordHasher<User>>(),
                CancellationToken.None,
                resetExistingPasswords: builder.Configuration.GetValue<bool>("Authentication:ResetTestAccountPasswords"));
        }
        else
        {
            app.Logger.LogWarning("Skipping DevelopmentTestAccountSeed because the configured database connection is not local.");
        }
    }
    await CatalogSeed.SeedAsync(dbContext, CancellationToken.None);
    await AiAssistantSeed.SeedAsync(dbContext, CancellationToken.None);
}

if (!app.Environment.IsDevelopment() && !app.Environment.IsEnvironment("Test") && !builder.Configuration.GetValue<bool>("Email:Enabled"))
{
    app.Logger.LogWarning("Email delivery is disabled (Email:Enabled=false). Verification OTP, password reset, and welcome emails will not be sent.");
}

app.UseExceptionHandler();
app.UseForwardedHeaders();
app.UseMiddleware<CorrelationIdMiddleware>();
app.Use(async (context, next) =>
{
    var stopwatch = Stopwatch.StartNew();
    await next();
    stopwatch.Stop();

    app.Logger.LogInformation(
        "HTTP {RequestMethod} {RequestPath} completed with {StatusCode} in {DurationMs}ms",
        context.Request.Method,
        context.Request.Path,
        context.Response.StatusCode,
        stopwatch.Elapsed.TotalMilliseconds);
});
app.UseStatusCodePages();
app.UseHttpsRedirection();
app.UseCors(CorsPolicyName);
app.UseResponseCompression();
var uploadsPath = Path.Combine(app.Environment.WebRootPath ?? Path.Combine(Directory.GetCurrentDirectory(), "wwwroot"), "uploads");
Directory.CreateDirectory(uploadsPath);
app.Use(async (context, next) =>
{
    if (context.Request.Path.StartsWithSegments("/uploads/chat", StringComparison.OrdinalIgnoreCase) ||
        context.Request.Path.StartsWithSegments("/uploads/ai-attachments", StringComparison.OrdinalIgnoreCase))
    {
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        return;
    }

    await next();
});
app.UseStaticFiles(new StaticFileOptions
{
    OnPrepareResponse = ctx =>
    {
        if (ctx.Context.Response.StatusCode == StatusCodes.Status200OK)
        {
            ctx.Context.Response.Headers.CacheControl = "public, max-age=86400";
        }
    }
});
var uploadsContentTypeProvider = new Microsoft.AspNetCore.StaticFiles.FileExtensionContentTypeProvider(
    new Dictionary<string, string>(DNTU.SkillBridge.Application.Files.DirectFileUploadPolicy.AllowedExtensionMimeMap, StringComparer.OrdinalIgnoreCase));
app.UseStaticFiles(new StaticFileOptions
{
    FileProvider = new Microsoft.Extensions.FileProviders.PhysicalFileProvider(uploadsPath),
    RequestPath = "/uploads",
    ServeUnknownFileTypes = false,
    ContentTypeProvider = uploadsContentTypeProvider,
    OnPrepareResponse = ctx =>
    {
        ctx.Context.Response.Headers["X-Content-Type-Options"] = "nosniff";
        if (!DNTU.SkillBridge.Application.Files.DirectFileUploadPolicy.IsSafeInlineContentType(ctx.Context.Response.ContentType))
        {
            ctx.Context.Response.Headers["Content-Disposition"] = "attachment";
            ctx.Context.Response.Headers["Content-Security-Policy"] = "default-src 'none'; sandbox";
        }
        if (ctx.Context.Response.StatusCode == StatusCodes.Status200OK)
        {
            ctx.Context.Response.Headers.CacheControl = "public, max-age=86400";
        }
    }
});
app.UseAuthentication();
app.UseAuthorization();
app.UseRateLimiter();
app.UseMiddleware<AiAgentRequestGuardMiddleware>();
app.MapHub<NotificationHub>("/hubs/notifications");
app.MapHub<ProjectHub>("/hubs/projects");
app.MapHub<DNTU.SkillBridge.Api.Realtime.ChatHub>("/hubs/chat");

if (app.Environment.IsDevelopment() || app.Environment.IsEnvironment("Test") || builder.Configuration.GetValue<bool>("Swagger:Enabled"))
{
    app.MapOpenApi();
    app.UseSwagger();
    app.UseSwaggerUI(options =>
    {
        options.SwaggerEndpoint("/swagger/v1/swagger.json", "DNTU SkillBridge API v1");
        options.RoutePrefix = "swagger";
        options.DocumentTitle = "DNTU SkillBridge API";
    });
}

app.MapHealthChecks("/health/live", new HealthCheckOptions
{
    Predicate = _ => false
});
app.MapHealthChecks("/health/ready");
app.MapControllers();

app.Run();

static bool IsLocalDatabaseConnection(string? connectionString)
{
    if (string.IsNullOrWhiteSpace(connectionString)) return false;
    try
    {
        var dataSource = new SqlConnectionStringBuilder(connectionString).DataSource?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(dataSource)) return false;

        var hostPart = dataSource.Split(',')[0].Split('\\')[0].Trim();
        return dataSource.StartsWith("(localdb)\\", StringComparison.OrdinalIgnoreCase)
            || hostPart.Equals("localhost", StringComparison.OrdinalIgnoreCase)
            || hostPart.Equals("127.0.0.1", StringComparison.OrdinalIgnoreCase)
            || hostPart.Equals("::1", StringComparison.OrdinalIgnoreCase)
            || hostPart.Equals(".", StringComparison.OrdinalIgnoreCase)
            || hostPart.Equals("(local)", StringComparison.OrdinalIgnoreCase);
    }
    catch (Exception ex) when (ex is ArgumentException or FormatException)
    {
        return false;
    }
}

public sealed class SwaggerTagDescriptionsDocumentFilter : Swashbuckle.AspNetCore.SwaggerGen.IDocumentFilter
{
    public void Apply(OpenApiDocument swaggerDoc, Swashbuckle.AspNetCore.SwaggerGen.DocumentFilterContext context)
    {
        swaggerDoc.Tags ??= new HashSet<OpenApiTag>();
        var filesTag = swaggerDoc.Tags.FirstOrDefault(t => t.Name == "Files");
        if (filesTag is not null)
        {
            filesTag.Description = "Upload file";
        }
        else
        {
            swaggerDoc.Tags.Add(new OpenApiTag
            {
                Name = "Files",
                Description = "Upload file"
            });
        }
    }
}

public partial class Program;
