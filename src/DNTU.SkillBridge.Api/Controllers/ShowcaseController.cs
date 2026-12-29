using Asp.Versioning;
using DNTU.SkillBridge.Application.Common;
using DNTU.SkillBridge.Application.Common.Security;
using DNTU.SkillBridge.Application.Showcase;
using DNTU.SkillBridge.Application.Showcase.Services;
using DNTU.SkillBridge.Application.Workspaces;
using DNTU.SkillBridge.Domain.Identity;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace DNTU.SkillBridge.Api.Controllers;

/// <summary>Public and workspace-managed endpoints powering the real-data "Sản phẩm sinh viên" showcase.</summary>
[ApiController]
[ApiVersion("1.0")]
[Route("api/v1/showcase")]
[Produces("application/json")]
public sealed class ShowcaseController(
    IShowcaseService showcaseService,
    IProjectAccessRepository projectAccessRepository,
    ICurrentUser currentUser) : ControllerBase
{
    /// <summary>Returns real-time showcase stats, featured projects, and full published list.</summary>
    [HttpGet("overview")]
    [AllowAnonymous]
    [ProducesResponseType(typeof(ApiResponse<ShowcaseOverviewResponse>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ShowcaseOverviewResponse>>> GetOverview(CancellationToken cancellationToken) =>
        Ok(new ApiResponse<ShowcaseOverviewResponse>(await showcaseService.GetOverviewAsync(cancellationToken)));

    /// <summary>Lists all published real student projects with live progress and demo sources.</summary>
    [HttpGet("student-products")]
    [AllowAnonymous]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyCollection<StudentProductResponse>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyCollection<StudentProductResponse>>>> GetStudentProducts(
        CancellationToken cancellationToken) =>
        Ok(new ApiResponse<IReadOnlyCollection<StudentProductResponse>>(
            await showcaseService.GetStudentProductsAsync(cancellationToken)));

    /// <summary>Returns a single real student product by slug or project code.</summary>
    [HttpGet("student-products/{slug}")]
    [AllowAnonymous]
    [ProducesResponseType(typeof(ApiResponse<StudentProductResponse>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<ApiResponse<StudentProductResponse>>> GetStudentProductBySlug(
        string slug, CancellationToken cancellationToken)
    {
        var product = await showcaseService.GetStudentProductBySlugAsync(slug, cancellationToken);
        return product is null ? NotFound() : Ok(new ApiResponse<StudentProductResponse>(product));
    }

    /// <summary>Stores a real customer inquiry for a student product and notifies project stakeholders.</summary>
    [HttpPost("student-products/{slug}/inquiries")]
    [AllowAnonymous]
    [EnableRateLimiting("register")]
    [ProducesResponseType(typeof(ApiResponse<ShowcaseInquiryResponse>), StatusCodes.Status201Created)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<ApiResponse<ShowcaseInquiryResponse>>> CreateInquiry(
        string slug,
        [FromBody] CreateShowcaseInquiryRequest request,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.FullName)
            || string.IsNullOrWhiteSpace(request.Company)
            || string.IsNullOrWhiteSpace(request.Email))
        {
            return BadRequest(new { message = "Vui lòng điền đầy đủ họ tên, doanh nghiệp và email liên hệ." });
        }

        var inquiry = await showcaseService.CreateInquiryAsync(
            slug,
            request,
            currentUser.IsAuthenticated ? currentUser.UserId : null,
            cancellationToken);

        return inquiry is null
            ? NotFound(new { message = "Không tìm thấy sản phẩm sinh viên." })
            : CreatedAtAction(nameof(GetStudentProductBySlug), new { slug = inquiry.ProductSlug }, new ApiResponse<ShowcaseInquiryResponse>(inquiry));
    }

    /// <summary>Gets the workspace showcase publishing config for a project (members, company, lecturer, or admin).</summary>
    [HttpGet("projects/{projectId:guid}/config")]
    [Authorize]
    [ProducesResponseType(typeof(ApiResponse<ProjectShowcaseConfigResponse>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<ApiResponse<ProjectShowcaseConfigResponse>>> GetProjectConfig(
        Guid projectId,
        CancellationToken cancellationToken)
    {
        var (allowed, canFeature) = await CheckProjectAccessAsync(projectId, cancellationToken);
        if (!allowed) return Forbid();

        var config = await showcaseService.GetProjectConfigAsync(projectId, canFeature, cancellationToken);
        return config is null ? NotFound() : Ok(new ApiResponse<ProjectShowcaseConfigResponse>(config));
    }

    /// <summary>Updates showcase publishing metadata and optionally toggles public TeamWorkspace IoT Lab sharing.</summary>
    [HttpPut("projects/{projectId:guid}/config")]
    [Authorize]
    [ProducesResponseType(typeof(ApiResponse<ProjectShowcaseConfigResponse>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<ApiResponse<ProjectShowcaseConfigResponse>>> UpdateProjectConfig(
        Guid projectId,
        [FromBody] UpdateProjectShowcaseConfigRequest request,
        CancellationToken cancellationToken)
    {
        var (allowed, canFeature) = await CheckProjectAccessAsync(projectId, cancellationToken);
        if (!allowed) return Forbid();

        var config = await showcaseService.UpsertProjectConfigAsync(projectId, request, canFeature, cancellationToken);
        return config is null ? NotFound() : Ok(new ApiResponse<ProjectShowcaseConfigResponse>(config));
    }

    private async Task<(bool Allowed, bool CanFeature)> CheckProjectAccessAsync(Guid projectId, CancellationToken ct)
    {
        if (currentUser.UserId is not { } userId) return (false, false);

        var isAdmin = currentUser.Roles.Any(r =>
            string.Equals(r, RoleNames.Admin, StringComparison.OrdinalIgnoreCase)
            || string.Equals(r, RoleNames.SuperAdmin, StringComparison.OrdinalIgnoreCase));
        if (isAdmin) return (true, true);

        var isCompany = await projectAccessRepository.HasCompanyAccessAsync(userId, projectId, ct);
        if (isCompany) return (true, true);

        var isLecturer = await projectAccessRepository.HasLecturerAccessAsync(userId, projectId, ct);
        if (isLecturer) return (true, true);

        var isStudent = await projectAccessRepository.HasActiveStudentMembershipAsync(userId, projectId, ct);
        return (isStudent, false);
    }
}
