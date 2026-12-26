namespace DNTU.SkillBridge.Application.Showcase.Services;

/// <summary>Public showcase read/inquiry operations and workspace publishing config operations.</summary>
public interface IShowcaseService
{
    Task<ShowcaseOverviewResponse> GetOverviewAsync(CancellationToken cancellationToken);

    Task<IReadOnlyCollection<StudentProductResponse>> GetStudentProductsAsync(CancellationToken cancellationToken);

    Task<StudentProductResponse?> GetStudentProductBySlugAsync(string slug, CancellationToken cancellationToken);

    Task<ShowcaseInquiryResponse?> CreateInquiryAsync(
        string slug,
        CreateShowcaseInquiryRequest request,
        Guid? requesterUserId,
        CancellationToken cancellationToken);

    Task<IReadOnlyCollection<ShowcaseInquiryResponse>> ListInquiriesAsync(CancellationToken cancellationToken);

    Task<ProjectShowcaseConfigResponse?> GetProjectConfigAsync(Guid projectId, bool canFeature, CancellationToken cancellationToken);

    Task<ProjectShowcaseConfigResponse?> UpsertProjectConfigAsync(
        Guid projectId,
        UpdateProjectShowcaseConfigRequest request,
        bool canFeature,
        CancellationToken cancellationToken);
}
