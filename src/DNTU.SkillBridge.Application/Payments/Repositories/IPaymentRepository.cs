using DNTU.SkillBridge.Application.Common;
using DNTU.SkillBridge.Domain.Payments;

namespace DNTU.SkillBridge.Application.Payments;

/// <summary>Data operations for funding orders and disbursements.</summary>
public interface IPaymentRepository
{
    Task<Guid?> FindCompanyIdByUserAsync(Guid companyUserId, CancellationToken cancellationToken);

    Task<bool> ProjectBelongsToCompanyAsync(Guid projectId, Guid companyId, CancellationToken cancellationToken);

    void AddFundingOrder(FundingOrder order);

    /// <summary>Reads a disbursement as a tracked entity so mutations are persisted.</summary>
    Task<Disbursement?> FindDisbursementAsync(Guid disbursementId, CancellationToken cancellationToken);

    Task<PagedResponse<AdminFundingOrderListItemResponse>> ListFundingOrdersAdminAsync(AdminFundingOrderListQuery query, CancellationToken cancellationToken);

    Task<PagedResponse<AdminDisbursementListItemResponse>> ListDisbursementsAdminAsync(AdminDisbursementListQuery query, CancellationToken cancellationToken);

    Task<PagedResponse<CompanyFundingOrderItemResponse>> ListFundingOrdersForCompanyAsync(Guid companyId, CompanyPaymentListQuery query, CancellationToken cancellationToken);

    Task<PagedResponse<CompanyDisbursementItemResponse>> ListDisbursementsForCompanyAsync(Guid companyId, CompanyPaymentListQuery query, CancellationToken cancellationToken);

    Task<CompanyProjectFundingResponse?> FindProjectFundingForCompanyAsync(Guid companyId, Guid projectId, CancellationToken cancellationToken);

    Task<(Guid StudentUserId, string ProjectTitle)?> GetDisbursementNotificationScopeAsync(
        Guid disbursementId, CancellationToken cancellationToken) => Task.FromResult<(Guid, string)?>(null);
}
