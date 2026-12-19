using System.Text;
using Asp.Versioning;
using DNTU.SkillBridge.Application.Analytics;
using DNTU.SkillBridge.Application.Common;
using DNTU.SkillBridge.Application.Common.Security;
using DNTU.SkillBridge.Domain.Identity;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace DNTU.SkillBridge.Api.Controllers;

[ApiController]
[ApiVersion("1.0")]
[Route("api/v1/admin/analytics")]
[Authorize]
[Produces("application/json")]
public sealed class AnalyticsController(IAnalyticsService analyticsService, ICurrentUser currentUser) : ControllerBase
{
    [HttpGet("overview")]
    public async Task<ActionResult<ApiResponse<AnalyticsOverviewResponse>>> Overview(CancellationToken cancellationToken)
    {
        if (!IsAdmin()) return Forbid();
        return Ok(new ApiResponse<AnalyticsOverviewResponse>(await analyticsService.GetOverviewAsync(cancellationToken)));
    }

    [HttpGet("skills/gaps")]
    public async Task<ActionResult<ApiResponse<IReadOnlyCollection<SkillAnalyticsResponse>>>> SkillGaps(CancellationToken cancellationToken)
    {
        if (!IsAdmin()) return Forbid();
        return Ok(new ApiResponse<IReadOnlyCollection<SkillAnalyticsResponse>>(await analyticsService.GetSkillsAsync(cancellationToken)));
    }

    [HttpGet("skills/demand")]
    public Task<ActionResult<ApiResponse<IReadOnlyCollection<SkillAnalyticsResponse>>>> SkillDemand(CancellationToken cancellationToken) => SkillGaps(cancellationToken);

    [HttpGet("skills/supply")]
    public Task<ActionResult<ApiResponse<IReadOnlyCollection<SkillAnalyticsResponse>>>> SkillSupply(CancellationToken cancellationToken) => SkillGaps(cancellationToken);

    [HttpPost("exports")]
    [ProducesResponseType(typeof(ApiResponse<ReportExportSummaryResponse>), StatusCodes.Status201Created)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<ApiResponse<ReportExportSummaryResponse>>> CreateExport(
        [FromBody] CreateReportExportRequest request,
        CancellationToken cancellationToken)
    {
        if (!IsAdmin()) return Forbid();
        try
        {
            var export = await analyticsService.CreateExportAsync(currentUser.UserId!.Value, request, cancellationToken);
            return CreatedAtAction(nameof(GetExport), new { exportId = export.Id }, new ApiResponse<ReportExportSummaryResponse>(export));
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }

    [HttpGet("exports")]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyCollection<ReportExportSummaryResponse>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyCollection<ReportExportSummaryResponse>>>> ListExports(
        [FromQuery] int take = 20,
        CancellationToken cancellationToken = default)
    {
        if (!IsAdmin()) return Forbid();
        return Ok(new ApiResponse<IReadOnlyCollection<ReportExportSummaryResponse>>(await analyticsService.ListExportsAsync(take, cancellationToken)));
    }

    [HttpGet("exports/{exportId:guid}")]
    [ProducesResponseType(typeof(ApiResponse<ReportExportSummaryResponse>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<ApiResponse<ReportExportSummaryResponse>>> GetExport(Guid exportId, CancellationToken cancellationToken)
    {
        if (!IsAdmin()) return Forbid();
        var export = await analyticsService.GetExportAsync(exportId, cancellationToken);
        return export is null ? NotFound() : Ok(new ApiResponse<ReportExportSummaryResponse>(export));
    }

    [HttpGet("exports/{exportId:guid}/download")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> DownloadExport(Guid exportId, CancellationToken cancellationToken)
    {
        if (!IsAdmin()) return Forbid();
        var file = await analyticsService.DownloadExportAsync(exportId, cancellationToken);
        if (file is null) return NotFound();

        Response.Headers["X-Content-Type-Options"] = "nosniff";
        return File(Encoding.UTF8.GetBytes(file.Content), file.ContentType, file.FileName);
    }

    private bool IsAdmin() => currentUser.Roles.Contains(RoleNames.Admin) || currentUser.Roles.Contains(RoleNames.SuperAdmin);
}
