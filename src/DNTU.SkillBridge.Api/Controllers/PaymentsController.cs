using Asp.Versioning;
using DNTU.SkillBridge.Application.Common;
using DNTU.SkillBridge.Application.Payments;
using DNTU.SkillBridge.Application.Common.Security;
using DNTU.SkillBridge.Domain.Identity;
using DNTU.SkillBridge.Domain.Payments;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace DNTU.SkillBridge.Api.Controllers;

public sealed record CreateFundingOrderRequest(long Amount);
public sealed record FundingOrderResponse(Guid Id, Guid ProjectId, string InvoiceCode, long Amount, string Currency, string Status, DateTimeOffset ExpiresAt);

[ApiController]
[ApiVersion("1.0")]
[Route("api/v1")]
[Authorize]
[Produces("application/json")]
public sealed class PaymentsController(IPaymentService paymentService, ICurrentUser currentUser) : ControllerBase
{
    [HttpPost("company/projects/{projectId:guid}/funding-orders")]
    public async Task<ActionResult<ApiResponse<FundingOrderResponse>>> CreateFundingOrder(
        Guid projectId,
        CreateFundingOrderRequest request,
        CancellationToken cancellationToken)
    {
        if (!currentUser.Roles.Contains(RoleNames.Company)) return Forbid();
        var order = await paymentService.CreateFundingOrderAsync(currentUser.UserId!.Value, projectId, request.Amount, cancellationToken);
        return order is null
            ? BadRequest()
            : Created(string.Empty, new ApiResponse<FundingOrderResponse>(new FundingOrderResponse(order.Id, order.ProjectId, order.InvoiceCode, order.Amount, order.Currency, order.Status.ToString(), order.ExpiresAt)));
    }

    [HttpGet("company/funding-orders")]
    public async Task<ActionResult<PagedResponse<CompanyFundingOrderItemResponse>>> ListCompanyFundingOrders(
        [FromQuery] CompanyPaymentListQuery query, CancellationToken cancellationToken)
    {
        if (!currentUser.Roles.Contains(RoleNames.Company)) return Forbid();
        if (query.Page < 1)
            ModelState.AddModelError(nameof(query.Page), "Page must be at least 1.");
        if (query.PageSize is < 1 or > PageQuery.MaximumPageSize)
            ModelState.AddModelError(nameof(query.PageSize), $"PageSize must be between 1 and {PageQuery.MaximumPageSize}.");
        if (Request.Query.ContainsKey(nameof(query.Status)) && query.Status?.Trim() is { Length: > 0 } &&
            !Enum.GetNames<FundingOrderStatus>().Contains(query.Status.Trim(), StringComparer.OrdinalIgnoreCase))
            ModelState.AddModelError(nameof(query.Status), "Status must be a valid funding order status.");
        if (!ModelState.IsValid) return ValidationProblem(ModelState);

        var result = await paymentService.ListFundingOrdersForCompanyAsync(currentUser.UserId!.Value, query, cancellationToken);
        return result is null ? Forbid() : Ok(result);
    }

    [HttpGet("company/disbursements")]
    public async Task<ActionResult<PagedResponse<CompanyDisbursementItemResponse>>> ListCompanyDisbursements(
        [FromQuery] CompanyPaymentListQuery query, CancellationToken cancellationToken)
    {
        if (!currentUser.Roles.Contains(RoleNames.Company)) return Forbid();
        if (query.Page < 1)
            ModelState.AddModelError(nameof(query.Page), "Page must be at least 1.");
        if (query.PageSize is < 1 or > PageQuery.MaximumPageSize)
            ModelState.AddModelError(nameof(query.PageSize), $"PageSize must be between 1 and {PageQuery.MaximumPageSize}.");
        if (Request.Query.ContainsKey(nameof(query.Status)) && query.Status?.Trim() is { Length: > 0 } &&
            !Enum.GetNames<DisbursementStatus>().Contains(query.Status.Trim(), StringComparer.OrdinalIgnoreCase))
            ModelState.AddModelError(nameof(query.Status), "Status must be a valid disbursement status.");
        if (!ModelState.IsValid) return ValidationProblem(ModelState);

        var result = await paymentService.ListDisbursementsForCompanyAsync(currentUser.UserId!.Value, query, cancellationToken);
        return result is null ? Forbid() : Ok(result);
    }

    [HttpGet("company/projects/{projectId:guid}/funding")]
    public async Task<ActionResult<ApiResponse<CompanyProjectFundingResponse>>> GetCompanyProjectFunding(
        Guid projectId, CancellationToken cancellationToken)
    {
        if (!currentUser.Roles.Contains(RoleNames.Company)) return Forbid();
        var funding = await paymentService.GetProjectFundingForCompanyAsync(currentUser.UserId!.Value, projectId, cancellationToken);
        return funding is null ? Forbid() : Ok(new ApiResponse<CompanyProjectFundingResponse>(funding));
    }

    [HttpPost("admin/disbursements/{disbursementId:guid}/start-processing")]
    public async Task<IActionResult> StartDisbursementProcessing(Guid disbursementId, CancellationToken cancellationToken)
    {
        if (!currentUser.Roles.Contains(RoleNames.Admin) && !currentUser.Roles.Contains(RoleNames.SuperAdmin)) return Forbid();
        return await paymentService.StartDisbursementProcessingAsync(disbursementId, cancellationToken) ? NoContent() : Conflict();
    }

    [HttpPost("admin/disbursements/{disbursementId:guid}/mark-paid")]
    public async Task<IActionResult> MarkDisbursementPaid(
        Guid disbursementId,
        [FromHeader(Name = "Idempotency-Key")] string? idempotencyKey,
        [FromQuery] string bankReference,
        CancellationToken cancellationToken)
    {
        if ((!currentUser.Roles.Contains(RoleNames.Admin) && !currentUser.Roles.Contains(RoleNames.SuperAdmin)) || string.IsNullOrWhiteSpace(idempotencyKey)) return Forbid();
        return await paymentService.MarkDisbursementPaidAsync(disbursementId, idempotencyKey, bankReference, cancellationToken) ? NoContent() : Conflict();
    }

    [HttpPost("admin/disbursements/{disbursementId:guid}/mark-failed")]
    public async Task<IActionResult> MarkDisbursementFailed(Guid disbursementId, [FromQuery] string? note, CancellationToken cancellationToken)
    {
        if (!currentUser.Roles.Contains(RoleNames.Admin) && !currentUser.Roles.Contains(RoleNames.SuperAdmin)) return Forbid();
        return await paymentService.MarkDisbursementFailedAsync(disbursementId, note, cancellationToken) ? NoContent() : Conflict();
    }

    [HttpPost("admin/disbursements/{disbursementId:guid}/cancel")]
    public async Task<IActionResult> CancelDisbursement(Guid disbursementId, [FromQuery] string? note, CancellationToken cancellationToken)
    {
        if (!currentUser.Roles.Contains(RoleNames.Admin) && !currentUser.Roles.Contains(RoleNames.SuperAdmin)) return Forbid();
        return await paymentService.CancelDisbursementAsync(disbursementId, note, cancellationToken) ? NoContent() : Conflict();
    }
}
