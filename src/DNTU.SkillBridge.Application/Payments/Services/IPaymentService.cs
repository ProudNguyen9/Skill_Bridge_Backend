using DNTU.SkillBridge.Application.Abstractions;
using DNTU.SkillBridge.Application.Common;
using DNTU.SkillBridge.Domain.Payments;

namespace DNTU.SkillBridge.Application.Payments;

public interface IPaymentService
{
    Task<FundingOrder?> CreateFundingOrderAsync(Guid companyUserId, Guid projectId, long amount, CancellationToken cancellationToken);

    Task<PagedResponse<AdminFundingOrderListItemResponse>> ListFundingOrdersAdminAsync(AdminFundingOrderListQuery query, CancellationToken cancellationToken);

    Task<PagedResponse<AdminDisbursementListItemResponse>> ListDisbursementsAdminAsync(AdminDisbursementListQuery query, CancellationToken cancellationToken);

    Task<PagedResponse<CompanyFundingOrderItemResponse>?> ListFundingOrdersForCompanyAsync(Guid companyUserId, CompanyPaymentListQuery query, CancellationToken cancellationToken);

    Task<PagedResponse<CompanyDisbursementItemResponse>?> ListDisbursementsForCompanyAsync(Guid companyUserId, CompanyPaymentListQuery query, CancellationToken cancellationToken);

    Task<CompanyProjectFundingResponse?> GetProjectFundingForCompanyAsync(Guid companyUserId, Guid projectId, CancellationToken cancellationToken);

    Task<bool> StartDisbursementProcessingAsync(Guid disbursementId, CancellationToken cancellationToken);

    Task<bool> MarkDisbursementPaidAsync(Guid disbursementId, string idempotencyKey, string bankReference, CancellationToken cancellationToken);

    Task<bool> MarkDisbursementFailedAsync(Guid disbursementId, string? note, CancellationToken cancellationToken);

    Task<bool> CancelDisbursementAsync(Guid disbursementId, string? note, CancellationToken cancellationToken);
}
