using System.Text.Json;
using DNTU.SkillBridge.Application.Showcase;
using DNTU.SkillBridge.Application.Showcase.Repositories;
using DNTU.SkillBridge.Domain.Showcase;
using DNTU.SkillBridge.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace DNTU.SkillBridge.Infrastructure.Repositories;

/// <summary>EF Core implementation of the public student-product showcase read queries.</summary>
public sealed class ShowcaseRepository(AppDbContext dbContext) : IShowcaseRepository
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    /// <summary>Lists active student products ordered by their curated sort order.</summary>
    public async Task<IReadOnlyCollection<StudentProductResponse>> GetStudentProductsAsync(CancellationToken cancellationToken)
    {
        var rows = await dbContext.StudentProducts
            .AsNoTracking()
            .Where(product => product.IsActive)
            .OrderBy(product => product.SortOrder)
            .ThenBy(product => product.Title)
            .ToListAsync(cancellationToken);

        return rows.Select(ToResponse).ToList();
    }

    /// <summary>Returns a single active student product by slug, or null when it does not exist.</summary>
    public async Task<StudentProductResponse?> GetStudentProductBySlugAsync(string slug, CancellationToken cancellationToken)
    {
        var normalized = slug.Trim().ToLowerInvariant();
        var product = await dbContext.StudentProducts
            .AsNoTracking()
            .FirstOrDefaultAsync(entity => entity.IsActive && entity.Slug == normalized, cancellationToken);

        return product is null ? null : ToResponse(product);
    }

    private static StudentProductResponse ToResponse(StudentProduct product) =>
        new(
            product.Slug,
            product.Title,
            product.Summary,
            ReadList<string>(product.DescriptionJson),
            product.Category,
            ReadList<string>(product.TechStackJson),
            product.AuthorType.ToString().ToLowerInvariant(),
            product.TeamName,
            ReadList<MemberDto>(product.MembersJson)
                .Select(member => new StudentProductMemberResponse(member.Name ?? string.Empty, member.Role ?? string.Empty, member.ClassName ?? string.Empty))
                .ToList(),
            product.Mentor,
            product.Course,
            product.ClientCompany,
            product.ClientLogo,
            product.DemoVideoUrl,
            product.DemoUrl,
            product.RepoUrl,
            product.License.ToString().ToLowerInvariant(),
            product.Price,
            product.PriceNote,
            product.Rating,
            product.ReviewsCount,
            product.InterestCount,
            product.Status.ToString().ToLowerInvariant(),
            ReadList<string>(product.FeaturesJson),
            ReadList<string>(product.OutcomesJson),
            ReadList<MetricDto>(product.MetricsJson)
                .Select(metric => new StudentProductMetricResponse(metric.Label ?? string.Empty, metric.Value ?? string.Empty))
                .ToList(),
            string.IsNullOrWhiteSpace(product.AccentKey) ? null : product.AccentKey,
            product.CoverImage,
            ReadList<string>(product.GalleryImagesJson),
            ReadList<SpecGroupDto>(product.SpecsJson)
                .Select(group => new StudentProductSpecGroupResponse(
                    group.Category ?? string.Empty,
                    (group.Items ?? new List<SpecItemDto>())
                        .Select(item => new StudentProductSpecItemResponse(item.Name ?? string.Empty, item.Value ?? string.Empty))
                        .ToList()))
                .ToList(),
            ReadList<string>(product.DeliverablesJson),
            product.Score,
            product.CreatedAt);

    private static List<T> ReadList<T>(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return new List<T>();
        }

        try
        {
            return JsonSerializer.Deserialize<List<T>>(json, JsonOptions) ?? new List<T>();
        }
        catch (JsonException)
        {
            return new List<T>();
        }
    }

    private sealed class MemberDto
    {
        public string? Name { get; set; }
        public string? Role { get; set; }
        public string? ClassName { get; set; }
    }

    private sealed class MetricDto
    {
        public string? Label { get; set; }
        public string? Value { get; set; }
    }

    private sealed class SpecItemDto
    {
        public string? Name { get; set; }
        public string? Value { get; set; }
    }

    private sealed class SpecGroupDto
    {
        public string? Category { get; set; }
        public List<SpecItemDto>? Items { get; set; }
    }
}
