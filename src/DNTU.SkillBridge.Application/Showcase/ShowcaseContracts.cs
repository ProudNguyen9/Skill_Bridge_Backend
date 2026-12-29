namespace DNTU.SkillBridge.Application.Showcase;

/// <summary>A team/author member of a published student product (from real project_members).</summary>
public sealed record StudentProductMemberResponse(
    string Name,
    string Role,
    string ClassName,
    string? AvatarUrl = null);

/// <summary>A headline metric of a student product computed from real project data.</summary>
public sealed record StudentProductMetricResponse(string Label, string Value);

/// <summary>A single spec row inside a spec group.</summary>
public sealed record StudentProductSpecItemResponse(string Name, string Value);

/// <summary>A named group of technical specs.</summary>
public sealed record StudentProductSpecGroupResponse(string Category, IReadOnlyCollection<StudentProductSpecItemResponse> Items);

/// <summary>Live project progress computed from real tasks and milestones.</summary>
public sealed record StudentProductProgressResponse(
    int ProgressPercent,
    int TotalTasks,
    int DoneTasks,
    int InProgressTasks,
    int ReviewTasks,
    int TodoTasks,
    int TotalMilestones,
    int CompletedMilestones);

/// <summary>A real milestone from dbo.project_milestones.</summary>
public sealed record StudentProductMilestoneResponse(
    Guid Id,
    string Title,
    string? Description,
    int Sequence,
    string Status,
    DateTimeOffset? DueAt);

/// <summary>A real submission snapshot from dbo.project_submissions and dbo.submission_versions.</summary>
public sealed record StudentProductSubmissionResponse(
    Guid Id,
    int VersionNumber,
    string Status,
    string? Summary,
    string? GithubUrl,
    string? DemoUrl,
    string? VideoUrl,
    string? FileUrl,
    string? FileName,
    string? FileContentType,
    DateTimeOffset CreatedAt);

/// <summary>A publicly shared TeamWorkspace Wiki page linked to this project.</summary>
public sealed record StudentProductWikiPageResponse(
    string ShareId,
    string Title,
    string EmbedUrl,
    string OpenUrl);

/// <summary>Interactive live demo sources resolved from real TeamWorkspace / submission / showcase config.</summary>
public sealed record StudentProductLiveDemoResponse(
    bool HasIotLive,
    bool Has3DModel,
    string? IotShareToken,
    string? IotEmbedUrl,
    string? IotOpenUrl,
    string? WebDemoUrl,
    string? VideoUrl,
    bool VideoIsDirectFile,
    string? RepoUrl,
    IReadOnlyCollection<StudentProductWikiPageResponse> PublicWikiPages);

/// <summary>Aggregated finalized academic evaluation scores from dbo.academic_evaluations.</summary>
public sealed record StudentProductEvaluationResponse(
    decimal? AverageScore,
    int EvaluationsCount,
    bool IsPassed);

/// <summary>Real-time overview stats aggregated across all published real projects.</summary>
public sealed record ShowcaseStatsResponse(
    int TotalProducts,
    int CompletedProducts,
    int InProgressProducts,
    int LiveDemoCount,
    int TotalTasksCompleted,
    int TotalTasks,
    int PartnerCompaniesCount,
    int StudentsInvolvedCount);

/// <summary>Combined payload for Home promotional showcase and /products catalog.</summary>
public sealed record ShowcaseOverviewResponse(
    ShowcaseStatsResponse Stats,
    IReadOnlyCollection<StudentProductResponse> Featured,
    IReadOnlyCollection<StudentProductResponse> Items);

/// <summary>Full public representation of a real student product for the showcase pages.</summary>
public sealed record StudentProductResponse(
    Guid ProjectId,
    string ProjectCode,
    string ProjectStatus,
    string ProjectKind,
    bool IsFeatured,
    bool IsPublished,
    string Slug,
    string Title,
    string Summary,
    IReadOnlyCollection<string> Description,
    string Category,
    IReadOnlyCollection<string> TechStack,
    string AuthorType,
    string? TeamName,
    IReadOnlyCollection<StudentProductMemberResponse> Members,
    string? Mentor,
    string? Course,
    string? ClientCompany,
    string? ClientLogo,
    string? DemoVideoUrl,
    string? DemoUrl,
    string? RepoUrl,
    string License,
    decimal? Price,
    string? PriceNote,
    decimal Rating,
    int ReviewsCount,
    int InterestCount,
    string Status,
    IReadOnlyCollection<string> Features,
    IReadOnlyCollection<string> Outcomes,
    IReadOnlyCollection<StudentProductMetricResponse> Metrics,
    string? AccentKey,
    string? CoverImage,
    IReadOnlyCollection<string> GalleryImages,
    IReadOnlyCollection<StudentProductSpecGroupResponse> Specs,
    IReadOnlyCollection<string> DeliverablesList,
    string? Score,
    StudentProductProgressResponse Progress,
    IReadOnlyCollection<StudentProductMilestoneResponse> Milestones,
    IReadOnlyCollection<StudentProductSubmissionResponse> Submissions,
    StudentProductLiveDemoResponse LiveDemo,
    StudentProductEvaluationResponse? Evaluation,
    string? ProblemStatement,
    string? BusinessRequirements,
    string? TechnicalConstraints,
    DateTimeOffset CreatedAt,
    DateTimeOffset? UpdatedAt = null);

public sealed record CreateShowcaseInquiryRequest(
    string Intent,
    string FullName,
    string Company,
    string Email,
    string? Message);

public sealed record ShowcaseInquiryResponse(
    Guid Id,
    Guid ProjectId,
    string ProductSlug,
    string ProductTitle,
    string Intent,
    string FullName,
    string Company,
    string Email,
    string? Message,
    DateTimeOffset CreatedAt,
    Guid? RequesterUserId,
    string Status);

public sealed record ProjectShowcaseConfigResponse(
    Guid ProjectId,
    string ProjectCode,
    string ProjectTitle,
    string ProjectSlug,
    string ProjectStatus,
    string ProjectKind,
    bool IsLinkedToTeamWorkspace,
    bool IsPublished,
    bool IsFeatured,
    bool CanFeature,
    bool IotShareEnabled,
    bool Has3DModel,
    string? IotShareToken,
    string? IotEmbedUrl,
    string? IotOpenUrl,
    string? TitleOverride,
    string? SummaryOverride,
    string? CategoryOverride,
    string License,
    decimal? Price,
    string? PriceNote,
    string? DemoUrl,
    string? DemoVideoUrl,
    string? RepoUrl,
    string? CoverImage,
    string? PublicWikiShareId,
    IReadOnlyCollection<StudentProductWikiPageResponse> AvailableWikiPages,
    IReadOnlyCollection<string> GalleryImages,
    IReadOnlyCollection<string> Features,
    IReadOnlyCollection<string> Outcomes,
    IReadOnlyCollection<string> DeliverablesList,
    IReadOnlyCollection<StudentProductSpecGroupResponse> Specs,
    string PublicPageUrl);

public sealed record UpdateProjectShowcaseConfigRequest(
    bool IsPublished,
    bool? IsFeatured,
    bool? EnableIotShare,
    string? TitleOverride,
    string? SummaryOverride,
    string? CategoryOverride,
    string License,
    decimal? Price,
    string? PriceNote,
    string? DemoUrl,
    string? DemoVideoUrl,
    string? RepoUrl,
    string? CoverImage,
    string? PublicWikiShareId,
    IReadOnlyCollection<string>? GalleryImages,
    IReadOnlyCollection<string>? Features,
    IReadOnlyCollection<string>? Outcomes,
    IReadOnlyCollection<string>? DeliverablesList,
    IReadOnlyCollection<StudentProductSpecGroupResponse>? Specs);
