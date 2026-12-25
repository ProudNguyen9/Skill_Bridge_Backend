using Asp.Versioning;
using DNTU.SkillBridge.Application.Common;
using DNTU.SkillBridge.Application.Showcase;
using DNTU.SkillBridge.Application.Showcase.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace DNTU.SkillBridge.Api.Controllers;

/// <summary>Public read-only endpoints powering the "Sản phẩm sinh viên" showcase pages.</summary>
[ApiController]
[ApiVersion("1.0")]
[Route("api/v1/showcase")]
[Produces("application/json")]
public sealed class ShowcaseController(IShowcaseService showcaseService) : ControllerBase
{
    /// <summary>Lists active student products ordered by their curated sort order.</summary>
    [HttpGet("student-products")]
    [AllowAnonymous]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyCollection<StudentProductResponse>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyCollection<StudentProductResponse>>>> GetStudentProducts(
        CancellationToken cancellationToken) =>
        Ok(new ApiResponse<IReadOnlyCollection<StudentProductResponse>>(
            await showcaseService.GetStudentProductsAsync(cancellationToken)));

    /// <summary>Returns a single student product by slug for the public detail page.</summary>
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
}
