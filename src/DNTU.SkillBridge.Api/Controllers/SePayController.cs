using Asp.Versioning;
using DNTU.SkillBridge.Application.Common;
using DNTU.SkillBridge.Application.Common.Security;
using DNTU.SkillBridge.Application.SePay;
using DNTU.SkillBridge.Domain.Identity;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace DNTU.SkillBridge.Api.Controllers;

[ApiController]
[ApiVersion("1.0")]
[Route("api/v1")]
[Produces("application/json")]
public sealed class SePayController(ISePayService sePayService, ICurrentUser currentUser) : ControllerBase
{
    private bool IsAdmin =>
        currentUser.Roles.Contains(RoleNames.Admin) || currentUser.Roles.Contains(RoleNames.SuperAdmin);

    private bool IsCompanyOrAdmin =>
        IsAdmin || currentUser.Roles.Contains(RoleNames.Company);

    [Authorize]
    [HttpGet("integrations/sepay/config")]
    [ProducesResponseType(typeof(ApiResponse<SePayPublicConfigResponse>), StatusCodes.Status200OK)]
    public ActionResult<ApiResponse<SePayPublicConfigResponse>> GetConfig() =>
        Ok(new ApiResponse<SePayPublicConfigResponse>(sePayService.GetPublicConfig()));

    [Authorize]
    [HttpGet("integrations/sepay/health")]
    [ProducesResponseType(typeof(ApiResponse<SePayHealthResponse>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<SePayHealthResponse>>> CheckHealth(CancellationToken cancellationToken)
    {
        if (!IsAdmin) return Forbid();
        var health = await sePayService.CheckHealthAsync(cancellationToken);
        return Ok(new ApiResponse<SePayHealthResponse>(health));
    }

    [Authorize]
    [HttpGet("company/projects/{projectId:guid}/allowance-overview")]
    [ProducesResponseType(typeof(ApiResponse<CompanyProjectAllowanceOverviewResponse>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<CompanyProjectAllowanceOverviewResponse>>> GetCompanyAllowanceOverview(
        Guid projectId, CancellationToken cancellationToken)
    {
        if (!IsCompanyOrAdmin) return Forbid();
        var result = await sePayService.GetCompanyAllowanceOverviewAsync(currentUser.UserId!.Value, IsAdmin, projectId, cancellationToken);
        return result is null ? NotFound() : Ok(new ApiResponse<CompanyProjectAllowanceOverviewResponse>(result));
    }

    [Authorize]
    [HttpPost("company/projects/{projectId:guid}/sepay-funding-orders")]
    [ProducesResponseType(typeof(ApiResponse<SePayFundingOrderItemResponse>), StatusCodes.Status201Created)]
    public async Task<ActionResult<ApiResponse<SePayFundingOrderItemResponse>>> CreateSePayFundingOrder(
        Guid projectId, CreateSePayFundingOrderRequest request, CancellationToken cancellationToken)
    {
        if (!currentUser.Roles.Contains(RoleNames.Company)) return Forbid();
        var created = await sePayService.CreateFundingOrderWithQrAsync(currentUser.UserId!.Value, projectId, request, cancellationToken);
        return created is null ? BadRequest() : Created(string.Empty, new ApiResponse<SePayFundingOrderItemResponse>(created));
    }

    [Authorize]
    [HttpPost("company/projects/{projectId:guid}/sepay-disbursements")]
    [ProducesResponseType(typeof(ApiResponse<SePayDisbursementItemResponse>), StatusCodes.Status201Created)]
    public async Task<ActionResult<ApiResponse<SePayDisbursementItemResponse>>> CreateSePayDisbursement(
        Guid projectId, CreateSePayDisbursementRequest request, CancellationToken cancellationToken)
    {
        if (!IsCompanyOrAdmin) return Forbid();
        var created = await sePayService.CreateDisbursementWithQrAsync(currentUser.UserId!.Value, IsAdmin, projectId, request, cancellationToken);
        return created is null ? BadRequest() : Created(string.Empty, new ApiResponse<SePayDisbursementItemResponse>(created));
    }

    [Authorize]
    [HttpGet("disbursements/{disbursementId:guid}/sepay-qr")]
    [ProducesResponseType(typeof(ApiResponse<SePayDisbursementItemResponse>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<SePayDisbursementItemResponse>>> GetDisbursementQr(
        Guid disbursementId, CancellationToken cancellationToken)
    {
        if (!IsCompanyOrAdmin) return Forbid();
        var item = await sePayService.GetDisbursementQrAsync(currentUser.UserId!.Value, IsAdmin, disbursementId, cancellationToken);
        return item is null ? NotFound() : Ok(new ApiResponse<SePayDisbursementItemResponse>(item));
    }

    [Authorize]
    [HttpPost("funding-orders/{fundingOrderId:guid}/verify-sepay")]
    [ProducesResponseType(typeof(ApiResponse<SePayVerifyResultResponse>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<SePayVerifyResultResponse>>> VerifyFundingOrder(
        Guid fundingOrderId, CancellationToken cancellationToken)
    {
        if (!IsCompanyOrAdmin) return Forbid();
        var result = await sePayService.VerifyFundingOrderAsync(currentUser.UserId!.Value, IsAdmin, fundingOrderId, cancellationToken);
        return result is null ? NotFound() : Ok(new ApiResponse<SePayVerifyResultResponse>(result));
    }

    [Authorize]
    [HttpPost("disbursements/{disbursementId:guid}/verify-sepay")]
    [ProducesResponseType(typeof(ApiResponse<SePayVerifyResultResponse>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<SePayVerifyResultResponse>>> VerifyDisbursement(
        Guid disbursementId, CancellationToken cancellationToken)
    {
        if (!IsCompanyOrAdmin) return Forbid();
        var result = await sePayService.VerifyDisbursementAsync(currentUser.UserId!.Value, IsAdmin, disbursementId, cancellationToken);
        return result is null ? NotFound() : Ok(new ApiResponse<SePayVerifyResultResponse>(result));
    }

    [Authorize]
    [HttpGet("student/payout-account")]
    [ProducesResponseType(typeof(ApiResponse<StudentPayoutAccountDto?>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<StudentPayoutAccountDto?>>> GetStudentPayoutAccount(CancellationToken cancellationToken)
    {
        if (!currentUser.Roles.Contains(RoleNames.Student)) return Forbid();
        var dto = await sePayService.GetStudentPayoutAccountAsync(currentUser.UserId!.Value, cancellationToken);
        return Ok(new ApiResponse<StudentPayoutAccountDto?>(dto));
    }

    [Authorize]
    [HttpPut("student/payout-account")]
    [ProducesResponseType(typeof(ApiResponse<StudentPayoutAccountDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<StudentPayoutAccountDto>>> UpsertStudentPayoutAccount(
        UpsertStudentPayoutAccountRequest request, CancellationToken cancellationToken)
    {
        if (!currentUser.Roles.Contains(RoleNames.Student)) return Forbid();
        var dto = await sePayService.UpsertStudentPayoutAccountAsync(currentUser.UserId!.Value, request, cancellationToken);
        return dto is null ? BadRequest() : Ok(new ApiResponse<StudentPayoutAccountDto>(dto));
    }

    [Authorize]
    [HttpGet("student/disbursements")]
    [ProducesResponseType(typeof(ApiResponse<StudentDisbursementSummaryResponse>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<StudentDisbursementSummaryResponse>>> GetStudentDisbursements(
        CancellationToken cancellationToken)
    {
        if (!currentUser.Roles.Contains(RoleNames.Student)) return Forbid();
        var summary = await sePayService.GetStudentDisbursementsAsync(currentUser.UserId!.Value, cancellationToken);
        return summary is null ? NotFound() : Ok(new ApiResponse<StudentDisbursementSummaryResponse>(summary));
    }

    [Authorize]
    [HttpPost("company/funding-orders/{fundingOrderId:guid}/checkout")]
    [ProducesResponseType(typeof(ApiResponse<SePayCheckoutResponse>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<SePayCheckoutResponse>>> Checkout(Guid fundingOrderId, CancellationToken cancellationToken)
    {
        if (!currentUser.Roles.Contains(RoleNames.Company)) return Forbid();
        var checkout = await sePayService.CreateCheckoutAsync(currentUser.UserId!.Value, fundingOrderId, cancellationToken);
        return checkout is null ? Conflict() : Ok(new ApiResponse<SePayCheckoutResponse>(checkout));
    }

    /// <summary>Official SePay.vn Webhook endpoint (returns 200 OK {"success": true}).</summary>
    [AllowAnonymous]
    [HttpPost("integrations/sepay/webhook")]
    public async Task<IActionResult> Webhook([FromBody] SePayWebhookPayload payload, CancellationToken cancellationToken)
    {
        var authHeader = Request.Headers.Authorization.ToString();
        var ok = await sePayService.ApplyWebhookAsync(payload, authHeader, cancellationToken);
        return ok ? Ok(new { success = true }) : Unauthorized(new { success = false });
    }

    [AllowAnonymous]
    [HttpPost("integrations/sepay/ipn")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Ipn(SePayIpnRequest request, CancellationToken cancellationToken) =>
        await sePayService.ApplyIpnAsync(request, cancellationToken) ? NoContent() : BadRequest();
}
