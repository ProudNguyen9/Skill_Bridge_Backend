namespace DNTU.SkillBridge.Application.Showcase.Services;

/// <summary>Public showcase read operations for the "Sản phẩm sinh viên" pages.</summary>
public interface IShowcaseService
{
    /// <summary>Lists active student products ordered by their curated sort order.</summary>
    Task<IReadOnlyCollection<StudentProductResponse>> GetStudentProductsAsync(CancellationToken cancellationToken);

    /// <summary>Returns a single active student product by slug, or null when it does not exist.</summary>
    Task<StudentProductResponse?> GetStudentProductBySlugAsync(string slug, CancellationToken cancellationToken);
}
