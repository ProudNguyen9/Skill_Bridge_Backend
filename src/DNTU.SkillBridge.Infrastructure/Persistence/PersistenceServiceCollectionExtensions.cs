using DNTU.SkillBridge.Application.Abstractions;
using DNTU.SkillBridge.Application.Administration;
using DNTU.SkillBridge.Application.AiAssistant.Abstractions;
using DNTU.SkillBridge.Application.Academics;
using DNTU.SkillBridge.Application.Analytics;
using DNTU.SkillBridge.Application.Applications;
using DNTU.SkillBridge.Application.Authentication;
using DNTU.SkillBridge.Application.Catalog;
using DNTU.SkillBridge.Application.Companies;
using DNTU.SkillBridge.Application.Commitments;
using DNTU.SkillBridge.Application.Files;
using DNTU.SkillBridge.Application.Lecturers;
using DNTU.SkillBridge.Application.Meetings;
using DNTU.SkillBridge.Application.Milestones;
using DNTU.SkillBridge.Application.Notifications;
using DNTU.SkillBridge.Application.News;
using DNTU.SkillBridge.Application.Payments;
using DNTU.SkillBridge.Application.Projects;
using DNTU.SkillBridge.Application.SePay;
using DNTU.SkillBridge.Application.Students;
using DNTU.SkillBridge.Application.Submissions;
using DNTU.SkillBridge.Application.Teams;
using DNTU.SkillBridge.Application.Workspaces;
using DNTU.SkillBridge.Infrastructure.Repositories;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace DNTU.SkillBridge.Infrastructure.Persistence;

public static class PersistenceServiceCollectionExtensions
{
    public static IServiceCollection AddPersistence(this IServiceCollection services, IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("Default");
        var host = configuration["Database:Host"];
        if (!string.IsNullOrWhiteSpace(host) && (string.IsNullOrWhiteSpace(connectionString) || connectionString.Contains("(localdb)")))
        {
            var db = configuration["Database:Name"];
            var user = configuration["Database:Username"];
            var pass = configuration["Database:Password"];
            if (string.IsNullOrWhiteSpace(db) || string.IsNullOrWhiteSpace(user) || string.IsNullOrWhiteSpace(pass))
            {
                throw new InvalidOperationException("Database:Name, Database:Username, and Database:Password are required when Database:Host is configured.");
            }

            var port = configuration["Database:Port"];
            var encrypt = !bool.TryParse(configuration["Database:Encrypt"], out var encryptVal) || encryptVal;
            var trust = bool.TryParse(configuration["Database:TrustServerCertificate"], out var trustVal) && trustVal;
            var timeout = int.TryParse(configuration["Database:ConnectTimeout"], out var timeoutVal) ? timeoutVal : 15;

            connectionString = new SqlConnectionStringBuilder
            {
                DataSource = string.IsNullOrWhiteSpace(port) ? host : $"{host},{port}",
                InitialCatalog = db,
                UserID = user,
                Password = pass,
                Encrypt = encrypt,
                TrustServerCertificate = trust,
                ConnectTimeout = timeout
            }.ConnectionString;
        }
        if (string.IsNullOrWhiteSpace(connectionString)) throw new InvalidOperationException("ConnectionStrings:Default or Database configuration is required.");


        services.AddDbContext<AppDbContext>(options =>
        {
            options.UseSqlServer(connectionString, sqlServer =>
            {
                sqlServer.UseCompatibilityLevel(150);
                sqlServer.UseQuerySplittingBehavior(QuerySplittingBehavior.SplitQuery);
            });
            options.UseQueryTrackingBehavior(QueryTrackingBehavior.TrackAll);
        });

        services.AddScoped<IUnitOfWork, UnitOfWork>();
        services.AddScoped<IAuthRepository, AuthRepository>();
        services.AddScoped<IApplicationRepository, ApplicationRepository>();
        services.AddScoped<ICatalogRepository, CatalogRepository>();
        services.AddScoped<IAnalyticsRepository, AnalyticsRepository>();
        services.AddScoped<IAdministrationRepository, AdminGovernanceRepository>();
        services.AddScoped<INotificationRepository, NotificationRepository>();
        services.AddScoped<IPaymentRepository, PaymentRepository>();
        services.AddScoped<ISePayRepository, SePayRepository>();
        services.AddScoped<DNTU.SkillBridge.Application.Showcase.Repositories.IShowcaseRepository, ShowcaseRepository>();
        services.AddScoped<ICommitmentRepository, CommitmentRepository>();
        services.AddScoped<IProjectAccessRepository, ProjectAccessRepository>();
        services.AddScoped<IWorkspaceRepository, WorkspaceRepository>();
        services.AddScoped<IProjectTaskRepository, ProjectTaskRepository>();
        services.AddScoped<ITaskCollaborationRepository, TaskCollaborationRepository>();
        services.AddScoped<IDashboardRepository, DashboardRepository>();
        services.AddScoped<ITeamRepository, TeamRepository>();
        services.AddScoped<ILecturerRepository, LecturerRepository>();
        services.AddScoped<IAcademicRepository, AcademicRepository>();
        services.AddScoped<IAcademicEvaluationRepository, AcademicEvaluationRepository>();
        services.AddScoped<IMilestoneRepository, MilestoneRepository>();
        services.AddScoped<ISavedProjectRepository, SavedProjectRepository>();
        services.AddScoped<IStudentRepository, StudentRepository>();
        services.AddScoped<ICompanyRepository, CompanyRepository>();
        services.AddScoped<IFileRepository, FileRepository>();
        services.AddScoped<IMeetingRepository, MeetingRepository>();
        services.AddScoped<IProjectRepository, ProjectRepository>();
        services.AddScoped<IProjectCompletionRepository, ProjectCompletionRepository>();
        services.AddScoped<ISubmissionRepository, SubmissionRepository>();
        services.AddScoped<ITechnicalReviewRepository, TechnicalReviewRepository>();
        services.AddScoped<IBusinessReviewRepository, BusinessReviewRepository>();
        services.AddScoped<IPortfolioRepository, PortfolioRepository>();
        services.AddScoped<INewsRepository, NewsRepository>();
        services.AddScoped<DNTU.SkillBridge.Application.Chat.Repositories.IChatRepository, DNTU.SkillBridge.Infrastructure.Repositories.ChatRepository>();
        services.AddScoped<DNTU.SkillBridge.Application.Social.Repositories.ISocialRepository, DNTU.SkillBridge.Infrastructure.Repositories.SocialRepository>();
        services.AddScoped<DNTU.SkillBridge.Application.Social.ISocialActivityWriter, DNTU.SkillBridge.Infrastructure.Repositories.SocialActivityWriter>();
        services.AddScoped<IAiAssistantRepository, AiAssistantRepository>();
        services.AddSingleton<IAiSecretEncryptionService, DNTU.SkillBridge.Infrastructure.AiAssistant.AiSecretProtector>();
        services.AddScoped<ILlmGateway, DNTU.SkillBridge.Infrastructure.AiAssistant.MultiProviderLlmGateway>();
        services.AddScoped<IAiAttachmentReader, DNTU.SkillBridge.Infrastructure.AiAssistant.AiAttachmentReader>();
        services.AddHttpClient(DNTU.SkillBridge.Infrastructure.Workspaces.TeamWorkspaceForwarder.HttpClientName, client =>
        {
            client.Timeout = TimeSpan.FromSeconds(10);
        });
        services.AddScoped<ITeamWorkspaceForwarder, DNTU.SkillBridge.Infrastructure.Workspaces.TeamWorkspaceForwarder>();

        return services;
    }
}
