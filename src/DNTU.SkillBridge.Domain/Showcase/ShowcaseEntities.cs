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
/// Published showcase metadata linked to a real <see cref="DNTU.SkillBridge.Domain.Projects.Project"/>.
/// Live progress, milestones, submissions, members, mentor, and TeamWorkspace IoT/Wiki demos
/// are always projected directly from real database records — never mocked.
/// </summary>
public sealed class StudentProduct : AuditableEntity
{
    public Guid? ProjectId { get; private set; }
    public bool IsPublished { get; private set; } = true;
    public bool IsFeatured { get; private set; }
    public string? PublicWikiShareId { get; private set; }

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

    /// <summary>Mutable showcase overrides linked to a real project.</summary>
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
        string DeliverablesJson,
        Guid? ProjectId = null,
        bool IsPublished = true,
        bool IsFeatured = false,
        string? PublicWikiShareId = null);

    public StudentProduct(string slug, Content content)
    {
        Slug = slug.Trim().ToLowerInvariant();
        Apply(content);
    }

    public StudentProduct(Guid projectId, string slug, string title, string summary, string category)
    {
        ProjectId = projectId;
        Slug = slug.Trim().ToLowerInvariant();
        Title = title.Trim();
        Summary = summary.Trim();
        Category = category.Trim();
        AuthorType = StudentProductAuthorType.TEAM;
        License = StudentProductLicense.REQUEST;
        Status = StudentProductStatus.SHOWCASE;
        IsPublished = true;
        IsFeatured = false;
        IsActive = true;
    }

    public void Update(Content content) => Apply(content);

    public void UpdateFromWorkspace(
        bool isPublished,
        bool isFeatured,
        string? titleOverride,
        string? summaryOverride,
        string? categoryOverride,
        StudentProductLicense license,
        decimal? price,
        string? priceNote,
        string? demoUrl,
        string? demoVideoUrl,
        string? repoUrl,
        string? coverImage,
        string? publicWikiShareId,
        string? galleryImagesJson,
        string? featuresJson,
        string? outcomesJson,
        string? deliverablesJson,
        string? specsJson)
    {
        IsPublished = isPublished;
        IsFeatured = isFeatured;
        IsActive = true;
        if (!string.IsNullOrWhiteSpace(titleOverride)) Title = titleOverride.Trim();
        if (!string.IsNullOrWhiteSpace(summaryOverride)) Summary = summaryOverride.Trim();
        if (!string.IsNullOrWhiteSpace(categoryOverride)) Category = categoryOverride.Trim();
        License = license;
        Price = price;
        PriceNote = BlankToNull(priceNote);
        DemoUrl = BlankToNull(demoUrl);
        DemoVideoUrl = BlankToNull(demoVideoUrl);
        RepoUrl = BlankToNull(repoUrl);
        CoverImage = BlankToNull(coverImage);
        PublicWikiShareId = BlankToNull(publicWikiShareId);
        if (galleryImagesJson is not null) GalleryImagesJson = JsonOrEmpty(galleryImagesJson);
        if (featuresJson is not null) FeaturesJson = JsonOrEmpty(featuresJson);
        if (outcomesJson is not null) OutcomesJson = JsonOrEmpty(outcomesJson);
        if (deliverablesJson is not null) DeliverablesJson = JsonOrEmpty(deliverablesJson);
        if (specsJson is not null) SpecsJson = JsonOrEmpty(specsJson);
        UpdatedAt = DateTimeOffset.UtcNow;
    }

    public void SetFeatured(bool isFeatured)
    {
        IsFeatured = isFeatured;
        UpdatedAt = DateTimeOffset.UtcNow;
    }

    public void IncrementInterestCount()
    {
        InterestCount += 1;
        UpdatedAt = DateTimeOffset.UtcNow;
    }

    public void Deactivate() => IsActive = false;

    public void Activate() => IsActive = true;

    private void Apply(Content content)
    {
        ProjectId = content.ProjectId;
        IsPublished = content.IsPublished;
        IsFeatured = content.IsFeatured;
        PublicWikiShareId = BlankToNull(content.PublicWikiShareId);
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

/// <summary>Persistent customer inquiry submitted from the public showcase pages.</summary>
public sealed class StudentProductInquiry : AuditableEntity
{
    public Guid ProjectId { get; private set; }
    public string ProductSlug { get; private set; } = string.Empty;
    public string ProductTitle { get; private set; } = string.Empty;
    public string Intent { get; private set; } = "cooperate";
    public string FullName { get; private set; } = string.Empty;
    public string Company { get; private set; } = string.Empty;
    public string Email { get; private set; } = string.Empty;
    public string? Message { get; private set; }
    public Guid? RequesterUserId { get; private set; }
    public string Status { get; private set; } = "NEW";

    private StudentProductInquiry() { }

    public StudentProductInquiry(
        Guid projectId,
        string productSlug,
        string productTitle,
        string intent,
        string fullName,
        string company,
        string email,
        string? message,
        Guid? requesterUserId)
    {
        ProjectId = projectId;
        ProductSlug = productSlug.Trim().ToLowerInvariant();
        ProductTitle = productTitle.Trim();
        Intent = intent.Trim();
        FullName = fullName.Trim();
        Company = company.Trim();
        Email = email.Trim();
        Message = string.IsNullOrWhiteSpace(message) ? null : message.Trim();
        RequesterUserId = requesterUserId;
        Status = "NEW";
    }
}
