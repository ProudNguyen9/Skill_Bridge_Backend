using DNTU.SkillBridge.Domain.Payments;

namespace DNTU.SkillBridge.Application.SePay;

public sealed record SePayProjectInfoRow(
    Guid ProjectId,
    string ProjectTitle,
    long AllowanceAmount,
    string Currency);

public sealed record SePayDisbursementRow(
    Disbursement Disbursement,
    string ProjectTitle,
    Guid StudentUserId,
    string StudentName,
    string StudentCode,
    string? StudentBankCode,
    string? StudentAccountNumberPlain,
    string? StudentAccountHolderName);

public sealed record SePayStudentCandidateRow(
    Guid StudentId,
    string StudentName,
    string StudentCode,
    string Email,
    string? BankCode,
    string? AccountNumberLast4,
    string? AccountHolderName);

/// <summary>Data operations for the SePay checkout, webhook, live polling, and disbursement flows.</summary>
public interface ISePayRepository
{
    Task<FundingOrder?> FindFundingOrderAsync(Guid fundingOrderId, CancellationToken cancellationToken);

    Task<FundingOrder?> FindFundingOrderTrackedAsync(Guid fundingOrderId, CancellationToken cancellationToken) =>
        Task.FromResult<FundingOrder?>(null);

    Task<bool> ProjectBelongsToUserAsync(Guid projectId, Guid companyUserId, CancellationToken cancellationToken);

    Task<bool> HasIpnEventAsync(string eventId, string transactionId, CancellationToken cancellationToken);

    Task<FundingOrder?> FindFundingOrderByInvoiceAsync(string invoiceCode, CancellationToken cancellationToken);

    Task<IReadOnlyList<FundingOrder>> ListPendingFundingOrdersAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<FundingOrder>>([]);

    Task<IReadOnlyList<FundingOrder>> ListProjectFundingOrdersAsync(Guid projectId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<FundingOrder>>([]);

    void AddFundingOrder(FundingOrder order) { }

    Task<ProjectFunding?> FindProjectFundingAsync(Guid projectId, CancellationToken cancellationToken);

    void AddProjectFunding(ProjectFunding funding);

    void AddSePayIpnEvent(SePayIpnEvent ipnEvent);

    void AddPaymentTransaction(PaymentTransaction transaction);

    Task<(string ProjectTitle, IReadOnlyCollection<Guid> CompanyUserIds)?> GetProjectFundingNotificationScopeAsync(
        Guid projectId, CancellationToken cancellationToken) => Task.FromResult<(string, IReadOnlyCollection<Guid>)?>(null);

    Task<SePayProjectInfoRow?> GetProjectInfoAsync(Guid projectId, CancellationToken cancellationToken) =>
        Task.FromResult<SePayProjectInfoRow?>(null);

    Task<IReadOnlyList<SePayDisbursementRow>> ListProjectDisbursementsAsync(Guid projectId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<SePayDisbursementRow>>([]);

    Task<SePayDisbursementRow?> FindDisbursementRowTrackedAsync(Guid disbursementId, CancellationToken cancellationToken) =>
        Task.FromResult<SePayDisbursementRow?>(null);

    Task<IReadOnlyList<SePayDisbursementRow>> ListOpenDisbursementsTrackedAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<SePayDisbursementRow>>([]);

    void AddDisbursement(Disbursement disbursement) { }

    Task<bool> StudentExistsAsync(Guid studentId, CancellationToken cancellationToken) =>
        Task.FromResult(false);

    Task<IReadOnlyList<SePayStudentCandidateRow>> ListProjectStudentCandidatesAsync(Guid projectId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<SePayStudentCandidateRow>>([]);

    Task<Guid?> FindStudentIdByUserIdAsync(Guid userId, CancellationToken cancellationToken) =>
        Task.FromResult<Guid?>(null);

    Task<(string BankCode, string AccountNumberPlain, string AccountNumberLast4, string AccountHolderName)?> GetStudentDefaultPayoutAccountAsync(
        Guid studentId, CancellationToken cancellationToken) =>
        Task.FromResult<(string, string, string, string)?>(null);

    Task UpsertStudentDefaultPayoutAccountAsync(
        Guid studentId, string bankCode, string accountNumberPlain, string accountHolderName, CancellationToken cancellationToken) =>
        Task.CompletedTask;

    Task<IReadOnlyList<SePayDisbursementRow>> ListStudentDisbursementsAsync(
        Guid studentId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<SePayDisbursementRow>>([]);
}
