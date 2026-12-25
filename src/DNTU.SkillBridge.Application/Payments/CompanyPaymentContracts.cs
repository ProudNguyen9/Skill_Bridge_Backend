using DNTU.SkillBridge.Application.Common;
using DNTU.SkillBridge.Domain.Payments;

namespace DNTU.SkillBridge.Application.Payments;

public sealed class CompanyPaymentListQuery : PageQuery
{
    public Guid? ProjectId { get; init; }
    public string? Status { get; init; }
}

public sealed record CompanyFundingOrderItemResponse(
    Guid Id,
    Guid ProjectId,
    string ProjectTitle,
    string InvoiceCode,
    long Amount,
    string Currency,
    FundingOrderStatus Status,
    string? Provider,
    DateTimeOffset ExpiresAt,
    DateTimeOffset CreatedAt,
    DateTimeOffset? PaidAt);

public sealed record CompanyDisbursementItemResponse(
    Guid Id,
    Guid ProjectId,
    string ProjectTitle,
    Guid StudentId,
    string StudentName,
    long Amount,
    string Currency,
    DisbursementStatus Status,
    DateTimeOffset CreatedAt,
    DateTimeOffset? PaidAt);

public sealed record CompanyProjectFundingResponse(
    Guid ProjectId,
    string ProjectTitle,
    long RequiredAmount,
    long FundedAmount,
    string Currency,
    ProjectFundingStatus Status);
