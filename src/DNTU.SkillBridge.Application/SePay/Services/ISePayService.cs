namespace DNTU.SkillBridge.Application.SePay;

public sealed record StudentPayoutAccountDto(
    string BankCode,
    string AccountNumber,
    string AccountNumberLast4,
    string AccountHolderName);

public sealed record UpsertStudentPayoutAccountRequest(
    string BankCode,
    string AccountNumber,
    string AccountHolderName);

public interface ISePayService
{
    Task<SePayCheckoutResponse?> CreateCheckoutAsync(Guid companyUserId, Guid fundingOrderId, CancellationToken cancellationToken);

    Task<bool> ApplyIpnAsync(SePayIpnRequest request, CancellationToken cancellationToken);

    SePayPublicConfigResponse GetPublicConfig();

    Task<CompanyProjectAllowanceOverviewResponse?> GetCompanyAllowanceOverviewAsync(
        Guid actorUserId, bool isAdmin, Guid projectId, CancellationToken cancellationToken);

    Task<SePayFundingOrderItemResponse?> CreateFundingOrderWithQrAsync(
        Guid companyUserId, Guid projectId, CreateSePayFundingOrderRequest request, CancellationToken cancellationToken);

    Task<SePayDisbursementItemResponse?> CreateDisbursementWithQrAsync(
        Guid actorUserId, bool isAdmin, Guid projectId, CreateSePayDisbursementRequest request, CancellationToken cancellationToken);

    Task<SePayDisbursementItemResponse?> GetDisbursementQrAsync(
        Guid actorUserId, bool isAdmin, Guid disbursementId, CancellationToken cancellationToken);

    Task<SePayVerifyResultResponse?> VerifyFundingOrderAsync(
        Guid actorUserId, bool isAdmin, Guid fundingOrderId, CancellationToken cancellationToken);

    Task<SePayVerifyResultResponse?> VerifyDisbursementAsync(
        Guid actorUserId, bool isAdmin, Guid disbursementId, CancellationToken cancellationToken);

    Task<bool> ApplyWebhookAsync(
        SePayWebhookPayload payload, string? authorizationHeader, CancellationToken cancellationToken);

    Task<StudentPayoutAccountDto?> GetStudentPayoutAccountAsync(Guid studentUserId, CancellationToken cancellationToken);

    Task<StudentPayoutAccountDto?> UpsertStudentPayoutAccountAsync(
        Guid studentUserId, UpsertStudentPayoutAccountRequest request, CancellationToken cancellationToken);

    Task<SePayHealthResponse> CheckHealthAsync(CancellationToken cancellationToken);

    Task<StudentDisbursementSummaryResponse?> GetStudentDisbursementsAsync(
        Guid studentUserId, CancellationToken cancellationToken);
}
