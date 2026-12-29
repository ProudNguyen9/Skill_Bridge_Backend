using System.ComponentModel.DataAnnotations;
using Asp.Versioning;
using DNTU.SkillBridge.Application.Common;
using DNTU.SkillBridge.Application.Common.Security;
using DNTU.SkillBridge.Application.Showcase;
using DNTU.SkillBridge.Application.Showcase.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace DNTU.SkillBridge.Api.Controllers;

/// <summary>Compatibility routes delegating directly to the real-data ShowcaseService (zero mock payloads).</summary>
[ApiController]
[ApiVersion("1.0")]
[Route("api/v1")]
[Produces("application/json")]
public sealed class StudentProductsController(
    IShowcaseService showcaseService,
    ICurrentUser currentUser) : ControllerBase
{
    [HttpGet("student-products")]
    [AllowAnonymous]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyCollection<StudentProductResponse>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyCollection<StudentProductResponse>>>> List(CancellationToken cancellationToken) =>
        Ok(new ApiResponse<IReadOnlyCollection<StudentProductResponse>>(
            await showcaseService.GetStudentProductsAsync(cancellationToken)));

    [HttpGet("student-products/{slug}")]
    [AllowAnonymous]
    [ProducesResponseType(typeof(ApiResponse<StudentProductResponse>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<ApiResponse<StudentProductResponse>>> GetBySlug(string slug, CancellationToken cancellationToken)
    {
        var match = await showcaseService.GetStudentProductBySlugAsync(slug, cancellationToken);
        return match is null ? NotFound() : Ok(new ApiResponse<StudentProductResponse>(match));
    }

    [HttpPost("student-products/{slug}/inquiries")]
    [AllowAnonymous]
    [EnableRateLimiting("register")]
    [ProducesResponseType(typeof(ApiResponse<ShowcaseInquiryResponse>), StatusCodes.Status201Created)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<ApiResponse<ShowcaseInquiryResponse>>> CreateInquiry(
        string slug,
        [FromBody] CreateStudentProductInquiryRequest request,
        CancellationToken cancellationToken)
    {
        var inquiry = await showcaseService.CreateInquiryAsync(
            slug,
            new CreateShowcaseInquiryRequest(request.Intent, request.FullName, request.Company, request.Email, request.Message),
            currentUser.IsAuthenticated ? currentUser.UserId : null,
            cancellationToken);

        return inquiry is null
            ? NotFound(new { message = "Không tìm thấy sản phẩm sinh viên." })
            : CreatedAtAction(nameof(GetBySlug), new { slug = inquiry.ProductSlug }, new ApiResponse<ShowcaseInquiryResponse>(inquiry));
    }

    [HttpGet("admin/student-products/inquiries")]
    [Authorize(Roles = "ADMIN,SUPER_ADMIN")]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyCollection<ShowcaseInquiryResponse>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyCollection<ShowcaseInquiryResponse>>>> ListInquiries(CancellationToken cancellationToken) =>
        Ok(new ApiResponse<IReadOnlyCollection<ShowcaseInquiryResponse>>(
            await showcaseService.ListInquiriesAsync(cancellationToken)));
}

public sealed class CreateStudentProductInquiryRequest
{
    [Required, StringLength(40, MinimumLength = 2)]
    public string Intent { get; init; } = "purchase";

    [Required, StringLength(150, MinimumLength = 2)]
    public string FullName { get; init; } = string.Empty;

    [Required, StringLength(200, MinimumLength = 2)]
    public string Company { get; init; } = string.Empty;

    [Required, EmailAddress, StringLength(320)]
    public string Email { get; init; } = string.Empty;

    [StringLength(2000)]
    public string? Message { get; init; }
}
