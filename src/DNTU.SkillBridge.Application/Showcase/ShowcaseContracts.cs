namespace DNTU.SkillBridge.Application.Showcase;

/// <summary>A team/author member of a published student product.</summary>
public sealed record StudentProductMemberResponse(string Name, string Role, string ClassName);

/// <summary>A headline metric of a student product (label + display value).</summary>
public sealed record StudentProductMetricResponse(string Label, string Value);

/// <summary>A single spec row inside a spec group.</summary>
public sealed record StudentProductSpecItemResponse(string Name, string Value);

/// <summary>A named group of technical specs.</summary>
public sealed record StudentProductSpecGroupResponse(string Category, IReadOnlyCollection<StudentProductSpecItemResponse> Items);

/// <summary>Full public representation of a student product for the showcase pages.</summary>
public sealed record StudentProductResponse(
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
    DateTimeOffset CreatedAt);
