using DNTU.SkillBridge.Application.Showcase.Repositories;

namespace DNTU.SkillBridge.Application.Showcase.Services;

public sealed class ShowcaseService(IShowcaseRepository showcaseRepository) : IShowcaseService
{
    public Task<ShowcaseOverviewResponse> GetOverviewAsync(CancellationToken cancellationToken) =>
        showcaseRepository.GetOverviewAsync(cancellationToken);

    public Task<IReadOnlyCollection<StudentProductResponse>> GetStudentProductsAsync(CancellationToken cancellationToken) =>
        showcaseRepository.GetStudentProductsAsync(cancellationToken);

    public Task<StudentProductResponse?> GetStudentProductBySlugAsync(string slug, CancellationToken cancellationToken) =>
        showcaseRepository.GetStudentProductBySlugAsync(slug, cancellationToken);

    public Task<ShowcaseInquiryResponse?> CreateInquiryAsync(
        string slug,
        CreateShowcaseInquiryRequest request,
        Guid? requesterUserId,
        CancellationToken cancellationToken) =>
        showcaseRepository.CreateInquiryAsync(slug, request, requesterUserId, cancellationToken);

    public Task<IReadOnlyCollection<ShowcaseInquiryResponse>> ListInquiriesAsync(CancellationToken cancellationToken) =>
        showcaseRepository.ListInquiriesAsync(cancellationToken);

    public Task<ProjectShowcaseConfigResponse?> GetProjectConfigAsync(Guid projectId, bool canFeature, CancellationToken cancellationToken) =>
        showcaseRepository.GetProjectConfigAsync(projectId, canFeature, cancellationToken);

    public Task<ProjectShowcaseConfigResponse?> UpsertProjectConfigAsync(
        Guid projectId,
        UpdateProjectShowcaseConfigRequest request,
        bool canFeature,
        CancellationToken cancellationToken) =>
        showcaseRepository.UpsertProjectConfigAsync(projectId, request, canFeature, cancellationToken);
}
