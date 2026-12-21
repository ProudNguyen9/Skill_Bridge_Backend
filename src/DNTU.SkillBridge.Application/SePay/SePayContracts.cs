using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;

namespace DNTU.SkillBridge.Application.SePay;

public sealed record SePayCheckoutResponse(Guid FundingOrderId, Uri CheckoutUrl, DateTimeOffset ExpiresAt);

public sealed class SePayIpnRequest
{
    [Required, StringLength(128)] public string EventId { get; init; } = string.Empty;
    [Required, StringLength(64)] public string InvoiceCode { get; init; } = string.Empty;
    [Required, StringLength(128)] public string TransactionId { get; init; } = string.Empty;
    [Range(1, long.MaxValue)] public long Amount { get; init; }
    [Required, StringLength(3, MinimumLength = 3)] public string Currency { get; init; } = "VND";
    [Required, StringLength(40)] public string Status { get; init; } = string.Empty;
    [Required, StringLength(128)] public string Signature { get; init; } = string.Empty;
    public DateTimeOffset OccurredAt { get; init; }
}

/// <summary>Official SePay.vn Webhook JSON payload specification.</summary>
public sealed class SePayWebhookPayload
{
    [JsonPropertyName("id")] public long Id { get; init; }
    [JsonPropertyName("gateway")] public string? Gateway { get; init; }
    [JsonPropertyName("transactionDate")] public string? TransactionDate { get; init; }
    [JsonPropertyName("accountNumber")] public string? AccountNumber { get; init; }
    [JsonPropertyName("subAccount")] public string? SubAccount { get; init; }
    [JsonPropertyName("code")] public string? Code { get; init; }
    [JsonPropertyName("content")] public string? Content { get; init; }
    [JsonPropertyName("transferType")] public string? TransferType { get; init; }
    [JsonPropertyName("description")] public string? Description { get; init; }
    [JsonPropertyName("transferAmount")] public long TransferAmount { get; init; }
    [JsonPropertyName("accumulated")] public long Accumulated { get; init; }
    [JsonPropertyName("referenceCode")] public string? ReferenceCode { get; init; }
}

public sealed record SePayUserTransactionItem(
    string Id,
    string BankBrandName,
    string AccountNumber,
    string TransactionDate,
    long AmountIn,
    long AmountOut,
    string TransactionContent,
    string? ReferenceNumber,
    string? Code);

public sealed record SePayApiTransactionsResult(
    bool Reachable,
    int? StatusCode,
    IReadOnlyList<SePayUserTransactionItem> Transactions,
    string? Error);

public interface ISePayApiClient
{
    Task<IReadOnlyList<SePayUserTransactionItem>> ListRecentTransactionsAsync(
        string? accountNumber,
        int limit,
        CancellationToken cancellationToken);

    async Task<SePayApiTransactionsResult> ListRecentTransactionsDetailedAsync(
        string? accountNumber,
        int limit,
        CancellationToken cancellationToken)
    {
        var items = await ListRecentTransactionsAsync(accountNumber, limit, cancellationToken);
        return new SePayApiTransactionsResult(true, 200, items, null);
    }
}

public sealed record SePayPublicConfigResponse(
    bool Enabled,
    string BankCode,
    string BankBin,
    string AccountNumber,
    string AccountHolderName,
    string TransferPrefix,
    string QrImageUrl,
    bool LiveApiConnected);

public sealed record CreateSePayFundingOrderRequest(
    [Range(1000, 1_000_000_000)] long Amount,
    [StringLength(300)] string? Note = null);

public sealed record CreateSePayDisbursementRequest(
    Guid StudentId,
    [Range(1000, 1_000_000_000)] long Amount,
    [StringLength(300)] string? Note = null);

public sealed record SePayFundingOrderItemResponse(
    Guid Id,
    Guid ProjectId,
    string InvoiceCode,
    string TransferContent,
    string QrImageUrl,
    string BankCode,
    string AccountNumber,
    string AccountHolderName,
    long Amount,
    string Currency,
    string Status,
    string? Provider,
    string? ProviderTransactionId,
    DateTimeOffset CreatedAt,
    DateTimeOffset ExpiresAt,
    DateTimeOffset? PaidAt);

public sealed record SePayDisbursementItemResponse(
    Guid Id,
    Guid ProjectId,
    string ProjectTitle,
    Guid StudentId,
    string StudentName,
    string StudentCode,
    string PaymentCode,
    string TransferContent,
    string QrImageUrl,
    string BankCode,
    string AccountNumber,
    string AccountHolderName,
    long Amount,
    string Currency,
    string Status,
    string? BankReference,
    string? Note,
    DateTimeOffset CreatedAt,
    DateTimeOffset? PaidAt);

public sealed record SePayProjectStudentCandidateResponse(
    Guid StudentId,
    string StudentName,
    string StudentCode,
    string Email,
    string? BankCode,
    string? AccountNumberMasked,
    string? AccountHolderName);

public sealed record SePayProjectFundingSummaryResponse(
    long RequiredAmount,
    long FundedAmount,
    long DisbursedAmount,
    long AvailableEscrowBalance,
    string Currency,
    string Status);

public sealed record CompanyProjectAllowanceOverviewResponse(
    Guid ProjectId,
    string ProjectTitle,
    long ProjectAllowanceAmount,
    string Currency,
    SePayPublicConfigResponse SePayConfig,
    SePayProjectFundingSummaryResponse Funding,
    IReadOnlyList<SePayFundingOrderItemResponse> FundingOrders,
    IReadOnlyList<SePayDisbursementItemResponse> Disbursements,
    IReadOnlyList<SePayProjectStudentCandidateResponse> Students);

public sealed record SePayVerifyResultResponse(
    bool Verified,
    string Status,
    string ReferenceCode,
    string? ProviderTransactionId,
    string? BankReference,
    long Amount,
    DateTimeOffset? PaidAt,
    string Message);

public sealed record SePayHealthResponse(
    bool Enabled,
    bool LiveApiConnected,
    bool Reachable,
    string BankCode,
    string AccountNumber,
    string AccountHolderName,
    string TransferPrefix,
    int RecentTransactionCount,
    string Message);

public sealed record StudentDisbursementSummaryResponse(
    long TotalReceivedAmount,
    long TotalPendingAmount,
    string Currency,
    StudentPayoutAccountDto? PayoutAccount,
    IReadOnlyList<SePayDisbursementItemResponse> Items);
