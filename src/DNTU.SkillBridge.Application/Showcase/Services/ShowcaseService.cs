using DNTU.SkillBridge.Application.Showcase.Repositories;

namespace DNTU.SkillBridge.Application.Showcase.Services;

public sealed class ShowcaseService(IShowcaseRepository showcaseRepository) : IShowcaseService
{
    /// <summary>Lists active student products ordered by their curated sort order.</summary>
    public Task<IReadOnlyCollection<StudentProductResponse>> GetStudentProductsAsync(CancellationToken cancellationToken) =>
        showcaseRepository.GetStudentProductsAsync(cancellationToken);

    /// <summary>Returns a single active student product by slug, or null when it does not exist.</summary>
    public Task<StudentProductResponse?> GetStudentProductBySlugAsync(string slug, CancellationToken cancellationToken) =>
        showcaseRepository.GetStudentProductBySlugAsync(slug, cancellationToken);
}
