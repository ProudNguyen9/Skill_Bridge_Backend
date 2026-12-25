namespace DNTU.SkillBridge.Application.Showcase.Repositories;

/// <summary>Read queries for the public student-product showcase.</summary>
public interface IShowcaseRepository
{
    /// <summary>Lists active student products ordered by their curated sort order.</summary>
    Task<IReadOnlyCollection<StudentProductResponse>> GetStudentProductsAsync(CancellationToken cancellationToken);

    /// <summary>Returns a single active student product by slug, or null when it does not exist.</summary>
    Task<StudentProductResponse?> GetStudentProductBySlugAsync(string slug, CancellationToken cancellationToken);
}
