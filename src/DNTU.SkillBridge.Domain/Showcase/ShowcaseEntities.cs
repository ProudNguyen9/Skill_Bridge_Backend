using DNTU.SkillBridge.Domain.Common;

namespace DNTU.SkillBridge.Domain.Showcase;

public enum StudentProductAuthorType
{
    TEAM = 1,
    INDIVIDUAL = 2
}

public enum StudentProductLicense
{
    PURCHASE = 1,
    REQUEST = 2,
    OPEN = 3
}

public enum StudentProductStatus
{
    AVAILABLE = 1,
    TRANSFERRED = 2,
    SHOWCASE = 3
}

/// <summary>
/// Published student product shown on the public "Sản phẩm sinh viên" showcase.
/// Nested collections (members, features, metrics, specs...) are stored as JSON columns,
/// matching the codebase convention for content blobs.
/// </summary>
public sealed class StudentProduct : AuditableEntity
{
    public string Slug { get; private set; } = string.Empty;
    public string Title { get; private set; } = string.Empty;
    public string Summary { get; private set; } = string.Empty;
    public string DescriptionJson { get; private set; } = "[]";
    public string Category { get; private set; } = string.Empty;
    public string TechStackJson { get; private set; } = "[]";
    public StudentProductAuthorType AuthorType { get; private set; }
    public string? TeamName { get; private set; }
    public string MembersJson { get; private set; } = "[]";
    public string? Mentor { get; private set; }
    public string? Course { get; private set; }
    public string? ClientCompany { get; private set; }
    public string? ClientLogo { get; private set; }
    public string? DemoVideoUrl { get; private set; }
    public string? DemoUrl { get; private set; }
    public string? RepoUrl { get; private set; }
    public StudentProductLicense License { get; private set; }
    public decimal? Price { get; private set; }
    public string? PriceNote { get; private set; }
    public decimal Rating { get; private set; }
    public int ReviewsCount { get; private set; }
    public int InterestCount { get; private set; }
    public StudentProductStatus Status { get; private set; }
    public string FeaturesJson { get; private set; } = "[]";
    public string OutcomesJson { get; private set; } = "[]";
    public string MetricsJson { get; private set; } = "[]";
    public string AccentKey { get; private set; } = string.Empty;
    public string? CoverImage { get; private set; }
    public string GalleryImagesJson { get; private set; } = "[]";
    public string SpecsJson { get; private set; } = "[]";
    public string DeliverablesJson { get; private set; } = "[]";
    public string? Score { get; private set; }
    public int SortOrder { get; private set; }
    public bool IsActive { get; private set; } = true;

    private StudentProduct() { }

    /// <summary>All mutable content of a student product, used by create and update alike.</summary>
    public sealed record Content(
        string Title,
        string Summary,
        string Category,
        StudentProductAuthorType AuthorType,
        StudentProductLicense License,
        StudentProductStatus Status,
        decimal Rating,
        int ReviewsCount,
        int InterestCount,
        int SortOrder,
        string? TeamName,
        string? Mentor,
        string? Course,
        string? ClientCompany,
        string? ClientLogo,
        string? DemoVideoUrl,
        string? DemoUrl,
        string? RepoUrl,
        decimal? Price,
        string? PriceNote,
        string? AccentKey,
        string? CoverImage,
        string? Score,
        string DescriptionJson,
        string TechStackJson,
        string MembersJson,
        string FeaturesJson,
        string OutcomesJson,
        string MetricsJson,
        string GalleryImagesJson,
        string SpecsJson,
        string DeliverablesJson);

    public StudentProduct(string slug, Content content)
    {
        Slug = slug.Trim().ToLowerInvariant();
        Apply(content);
    }

    public void Update(Content content) => Apply(content);

    public void Deactivate() => IsActive = false;

    public void Activate() => IsActive = true;

    private void Apply(Content content)
    {
        Title = content.Title.Trim();
        Summary = content.Summary.Trim();
        Category = content.Category.Trim();
        AuthorType = content.AuthorType;
        License = content.License;
        Status = content.Status;
        Rating = content.Rating;
        ReviewsCount = content.ReviewsCount;
        InterestCount = content.InterestCount;
        SortOrder = content.SortOrder;
        TeamName = BlankToNull(content.TeamName);
        Mentor = BlankToNull(content.Mentor);
        Course = BlankToNull(content.Course);
        ClientCompany = BlankToNull(content.ClientCompany);
        ClientLogo = BlankToNull(content.ClientLogo);
        DemoVideoUrl = BlankToNull(content.DemoVideoUrl);
        DemoUrl = BlankToNull(content.DemoUrl);
        RepoUrl = BlankToNull(content.RepoUrl);
        Price = content.Price;
        PriceNote = BlankToNull(content.PriceNote);
        AccentKey = content.AccentKey?.Trim() ?? string.Empty;
        CoverImage = BlankToNull(content.CoverImage);
        Score = BlankToNull(content.Score);
        DescriptionJson = JsonOrEmpty(content.DescriptionJson);
        TechStackJson = JsonOrEmpty(content.TechStackJson);
        MembersJson = JsonOrEmpty(content.MembersJson);
        FeaturesJson = JsonOrEmpty(content.FeaturesJson);
        OutcomesJson = JsonOrEmpty(content.OutcomesJson);
        MetricsJson = JsonOrEmpty(content.MetricsJson);
        GalleryImagesJson = JsonOrEmpty(content.GalleryImagesJson);
        SpecsJson = JsonOrEmpty(content.SpecsJson);
        DeliverablesJson = JsonOrEmpty(content.DeliverablesJson);
    }

    private static string? BlankToNull(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string JsonOrEmpty(string? value) =>
        string.IsNullOrWhiteSpace(value) ? "[]" : value;
}
