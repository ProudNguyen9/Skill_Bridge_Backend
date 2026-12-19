using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using DNTU.SkillBridge.Application.Abstractions;
using DNTU.SkillBridge.Application.Common.Options;
using DNTU.SkillBridge.Application.Notifications;
using DNTU.SkillBridge.Domain.Payments;
using Microsoft.Extensions.Options;

namespace DNTU.SkillBridge.Application.SePay;

/// <summary>Handles real SePay VietQR generation, official SePay webhooks, and live SePay User API verification.</summary>
public sealed partial class SePayService(
    ISePayRepository sePayRepository,
    IOutboxEnqueuer outboxEnqueuer,
    IUnitOfWork unitOfWork,
    IOptions<SePayOptions> options,
    INotificationWriter? notificationWriter = null,
    ISePayApiClient? sePayApiClient = null) : ISePayService
{
    public SePayPublicConfigResponse GetPublicConfig()
    {
        var cfg = options.Value;
        var bankCode = string.IsNullOrWhiteSpace(cfg.BankCode) ? "VietinBank" : cfg.BankCode.Trim();
        var bankBin = string.IsNullOrWhiteSpace(cfg.BankBin) ? "970415" : cfg.BankBin.Trim();
        var accountNumber = string.IsNullOrWhiteSpace(cfg.AccountNumber) ? string.Empty : cfg.AccountNumber.Trim();
        var holder = string.IsNullOrWhiteSpace(cfg.AccountHolderName) ? "DNTU SKILLBRIDGE ESCROW" : cfg.AccountHolderName.Trim();
        var prefix = string.IsNullOrWhiteSpace(cfg.TransferPrefix) ? "SEVQR" : cfg.TransferPrefix.Trim().ToUpperInvariant();
        var sampleDes = string.IsNullOrWhiteSpace(prefix) ? "DNTUSKILLBRIDGE" : $"{prefix} DNTUSKILLBRIDGE";
        var qrUrl = string.IsNullOrWhiteSpace(accountNumber)
            ? string.Empty
            : BuildSePayQrImageUrl(cfg.QrImageBaseUrl, bankCode, accountNumber, amount: null, sampleDes);

        return new SePayPublicConfigResponse(
            Enabled: cfg.Enabled && cfg.HasBankQrConfig,
            BankCode: bankCode,
            BankBin: bankBin,
            AccountNumber: accountNumber,
            AccountHolderName: holder,
            TransferPrefix: prefix,
            QrImageUrl: qrUrl,
            LiveApiConnected: cfg.Enabled && !string.IsNullOrWhiteSpace(cfg.ApiToken));
    }

    public async Task<SePayCheckoutResponse?> CreateCheckoutAsync(Guid companyUserId, Guid fundingOrderId, CancellationToken cancellationToken)
    {
        var order = await sePayRepository.FindFundingOrderAsync(fundingOrderId, cancellationToken);
        if (order is null || order.Status != FundingOrderStatus.PENDING_PAYMENT || order.ExpiresAt <= DateTimeOffset.UtcNow ||
            !await sePayRepository.ProjectBelongsToUserAsync(order.ProjectId, companyUserId, cancellationToken))
        {
            return null;
        }

        var cfg = options.Value;
        if (!cfg.Enabled)
        {
            return null;
        }

        var gateway = cfg.PaymentGateway;
        if (Uri.TryCreate(gateway.CheckoutUrl, UriKind.Absolute, out var baseUri) &&
            !string.IsNullOrWhiteSpace(gateway.MerchantId) &&
            !string.IsNullOrWhiteSpace(gateway.SecretKey))
        {
            var payload = $"invoice={Uri.EscapeDataString(order.InvoiceCode)}&amount={order.Amount}&currency={order.Currency}&merchant={Uri.EscapeDataString(gateway.MerchantId)}";
            var signature = Sign(payload, gateway.SecretKey);
            return new SePayCheckoutResponse(order.Id, new Uri($"{baseUri}?{payload}&signature={signature}"), order.ExpiresAt);
        }

        if (cfg.HasBankQrConfig)
        {
            var pub = GetPublicConfig();
            var content = BuildTransferContent(pub.TransferPrefix, order.InvoiceCode);
            var qrUri = new Uri(BuildSePayQrImageUrl(cfg.QrImageBaseUrl, pub.BankCode, pub.AccountNumber, order.Amount, content));
            return new SePayCheckoutResponse(order.Id, qrUri, order.ExpiresAt);
        }

        return null;
    }

    public async Task<CompanyProjectAllowanceOverviewResponse?> GetCompanyAllowanceOverviewAsync(
        Guid actorUserId, bool isAdmin, Guid projectId, CancellationToken cancellationToken)
    {
        if (!isAdmin && !await sePayRepository.ProjectBelongsToUserAsync(projectId, actorUserId, cancellationToken))
        {
            return null;
        }

        var projectInfo = await sePayRepository.GetProjectInfoAsync(projectId, cancellationToken);
        if (projectInfo is null) return null;

        var pub = GetPublicConfig();
        var funding = await sePayRepository.FindProjectFundingAsync(projectId, cancellationToken);
        var orders = await sePayRepository.ListProjectFundingOrdersAsync(projectId, cancellationToken);
        var disbursements = await sePayRepository.ListProjectDisbursementsAsync(projectId, cancellationToken);
        var candidates = await sePayRepository.ListProjectStudentCandidatesAsync(projectId, cancellationToken);

        var disbursedTotal = disbursements
            .Where(d => d.Disbursement.Status == DisbursementStatus.PAID)
            .Sum(d => d.Disbursement.Amount);
        var fundedTotal = funding?.FundedAmount ?? orders.Where(o => o.Status == FundingOrderStatus.PAID).Sum(o => o.Amount);
        var requiredTotal = funding?.RequiredAmount ?? projectInfo.AllowanceAmount;
        var fundingStatus = funding?.Status.ToString() ?? (requiredTotal == 0 ? "NOT_REQUIRED" : "NOT_FUNDED");

        var orderDtos = orders.Select(o => MapFundingOrder(o, pub)).ToList();
        var disbDtos = disbursements.Select(d => MapDisbursement(d, pub)).ToList();
        var studentDtos = candidates.Select(c => new SePayProjectStudentCandidateResponse(
            c.StudentId,
            c.StudentName,
            c.StudentCode,
            c.Email,
            c.BankCode,
            string.IsNullOrWhiteSpace(c.AccountNumberLast4) ? null : $"****{c.AccountNumberLast4}",
            c.AccountHolderName)).ToList();

        return new CompanyProjectAllowanceOverviewResponse(
            ProjectId: projectInfo.ProjectId,
            ProjectTitle: projectInfo.ProjectTitle,
            ProjectAllowanceAmount: projectInfo.AllowanceAmount,
            Currency: projectInfo.Currency,
            SePayConfig: pub,
            Funding: new SePayProjectFundingSummaryResponse(
                RequiredAmount: requiredTotal,
                FundedAmount: fundedTotal,
                DisbursedAmount: disbursedTotal,
                AvailableEscrowBalance: Math.Max(0, fundedTotal - disbursedTotal),
                Currency: projectInfo.Currency,
                Status: fundingStatus),
            FundingOrders: orderDtos,
            Disbursements: disbDtos,
            Students: studentDtos);
    }

    public async Task<SePayFundingOrderItemResponse?> CreateFundingOrderWithQrAsync(
        Guid companyUserId, Guid projectId, CreateSePayFundingOrderRequest request, CancellationToken cancellationToken)
    {
        if (request.Amount < 1000 || !await sePayRepository.ProjectBelongsToUserAsync(projectId, companyUserId, cancellationToken))
        {
            return null;
        }

        var invoiceCode = $"SBFUND{Guid.CreateVersion7():N}"[..16].ToUpperInvariant();
        var order = new FundingOrder(
            projectId,
            invoiceCode,
            request.Amount,
            "VND",
            DateTimeOffset.UtcNow.AddMinutes(60));
        order.MarkPending();
        sePayRepository.AddFundingOrder(order);
        await unitOfWork.SaveChangesAsync(cancellationToken);

        return MapFundingOrder(order, GetPublicConfig());
    }

    public async Task<SePayDisbursementItemResponse?> CreateDisbursementWithQrAsync(
        Guid actorUserId, bool isAdmin, Guid projectId, CreateSePayDisbursementRequest request, CancellationToken cancellationToken)
    {
        if (request.Amount < 1000) return null;
        if (!isAdmin && !await sePayRepository.ProjectBelongsToUserAsync(projectId, actorUserId, cancellationToken))
        {
            return null;
        }
        if (!await sePayRepository.StudentExistsAsync(request.StudentId, cancellationToken))
        {
            return null;
        }

        var disbursement = new Disbursement(projectId, request.StudentId, request.Amount, "VND");
        if (!string.IsNullOrWhiteSpace(request.Note))
        {
            disbursement.SetNote(request.Note);
        }
        disbursement.StartProcessing();
        sePayRepository.AddDisbursement(disbursement);
        await unitOfWork.SaveChangesAsync(cancellationToken);

        var row = await sePayRepository.FindDisbursementRowTrackedAsync(disbursement.Id, cancellationToken);
        return row is null ? null : MapDisbursement(row, GetPublicConfig());
    }

    public async Task<SePayDisbursementItemResponse?> GetDisbursementQrAsync(
        Guid actorUserId, bool isAdmin, Guid disbursementId, CancellationToken cancellationToken)
    {
        var row = await sePayRepository.FindDisbursementRowTrackedAsync(disbursementId, cancellationToken);
        if (row is null) return null;
        if (!isAdmin && !await sePayRepository.ProjectBelongsToUserAsync(row.Disbursement.ProjectId, actorUserId, cancellationToken))
        {
            return null;
        }
        return MapDisbursement(row, GetPublicConfig());
    }

    public async Task<SePayVerifyResultResponse?> VerifyFundingOrderAsync(
        Guid actorUserId, bool isAdmin, Guid fundingOrderId, CancellationToken cancellationToken)
    {
        var order = await sePayRepository.FindFundingOrderTrackedAsync(fundingOrderId, cancellationToken);
        if (order is null) return null;
        if (!isAdmin && !await sePayRepository.ProjectBelongsToUserAsync(order.ProjectId, actorUserId, cancellationToken))
        {
            return null;
        }

        if (order.Status == FundingOrderStatus.PAID)
        {
            return new SePayVerifyResultResponse(
                true, order.Status.ToString(), order.InvoiceCode, order.ProviderTransactionId, order.ProviderTransactionId, order.Amount, order.PaidAt,
                "Đã xác nhận thanh toán thành công từ ngân hàng qua SePay.");
        }

        if (sePayApiClient is null || !options.Value.Enabled || string.IsNullOrWhiteSpace(options.Value.ApiToken))
        {
            return new SePayVerifyResultResponse(
                false, order.Status.ToString(), order.InvoiceCode, null, null, order.Amount, null,
                "Chưa kết nối SePay API Token để đối soát trực tuyến.");
        }

        var apiResult = await sePayApiClient.ListRecentTransactionsDetailedAsync(options.Value.AccountNumber, 25, cancellationToken);
        if (!apiResult.Reachable)
        {
            return new SePayVerifyResultResponse(
                false, order.Status.ToString(), order.InvoiceCode, null, null, order.Amount, null,
                apiResult.Error ?? "Không thể kết nối SePay API để đối soát lúc này.");
        }

        var normalizedInvoice = NormalizeAlphaNumeric(order.InvoiceCode);

        var matched = apiResult.Transactions.FirstOrDefault(tx =>
            tx.AmountIn == order.Amount &&
            (ContainsToken(tx.TransactionContent, normalizedInvoice) || ContainsToken(tx.Code, normalizedInvoice)));

        if (matched is null)
        {
            return new SePayVerifyResultResponse(
                false, order.Status.ToString(), order.InvoiceCode, null, null, order.Amount, null,
                "Đang chờ ngân hàng & SePay ghi nhận giao dịch chuyển khoản...");
        }

        var occurredAt = ParseVietnamDateTime(matched.TransactionDate);
        var txRef = string.IsNullOrWhiteSpace(matched.ReferenceNumber) ? $"SEPAY-{matched.Id}" : matched.ReferenceNumber!;
        await ApplyFundingOrderPaymentCoreAsync(order, $"sepay-api-{matched.Id}", txRef, occurredAt, cancellationToken);

        return new SePayVerifyResultResponse(
            true, order.Status.ToString(), order.InvoiceCode, txRef, txRef, order.Amount, order.PaidAt,
            $"Thanh toán thật đã khớp thành công qua SePay ({matched.BankBrandName} • Mã GD: {txRef}).");
    }

    public async Task<SePayVerifyResultResponse?> VerifyDisbursementAsync(
        Guid actorUserId, bool isAdmin, Guid disbursementId, CancellationToken cancellationToken)
    {
        var row = await sePayRepository.FindDisbursementRowTrackedAsync(disbursementId, cancellationToken);
        if (row is null) return null;
        var disbursement = row.Disbursement;
        if (!isAdmin && !await sePayRepository.ProjectBelongsToUserAsync(disbursement.ProjectId, actorUserId, cancellationToken))
        {
            return null;
        }

        var paymentCode = BuildDisbursementPaymentCode(disbursement.Id);
        if (disbursement.Status == DisbursementStatus.PAID)
        {
            return new SePayVerifyResultResponse(
                true, disbursement.Status.ToString(), paymentCode, disbursement.BankReference, disbursement.BankReference, disbursement.Amount, disbursement.PaidAt,
                "Lệnh giải ngân đã được xác nhận chi trả thành công.");
        }

        if (sePayApiClient is null || !options.Value.Enabled || string.IsNullOrWhiteSpace(options.Value.ApiToken))
        {
            return new SePayVerifyResultResponse(
                false, disbursement.Status.ToString(), paymentCode, null, null, disbursement.Amount, null,
                "Chưa kết nối SePay API Token để đối soát trực tuyến.");
        }

        var apiResult = await sePayApiClient.ListRecentTransactionsDetailedAsync(options.Value.AccountNumber, 25, cancellationToken);
        if (!apiResult.Reachable)
        {
            return new SePayVerifyResultResponse(
                false, disbursement.Status.ToString(), paymentCode, null, null, disbursement.Amount, null,
                apiResult.Error ?? "Không thể kết nối SePay API để đối soát lúc này.");
        }

        var normalizedCode = NormalizeAlphaNumeric(paymentCode);

        // Matches EITHER outgoing payout from SePay account (amount_out) OR direct company QR settlement into SePay account (amount_in)
        var matched = apiResult.Transactions.FirstOrDefault(tx =>
            (tx.AmountIn == disbursement.Amount || tx.AmountOut == disbursement.Amount) &&
            (ContainsToken(tx.TransactionContent, normalizedCode) || ContainsToken(tx.Code, normalizedCode)));

        if (matched is null)
        {
            return new SePayVerifyResultResponse(
                false, disbursement.Status.ToString(), paymentCode, null, null, disbursement.Amount, null,
                "Đang chờ ngân hàng & SePay ghi nhận giao dịch giải ngân...");
        }

        var occurredAt = ParseVietnamDateTime(matched.TransactionDate);
        var bankRef = string.IsNullOrWhiteSpace(matched.ReferenceNumber) ? $"SEPAY-{matched.Id}" : matched.ReferenceNumber!;
        await ApplyDisbursementPaymentCoreAsync(row, $"sepay-tx-{matched.Id}", bankRef, occurredAt, cancellationToken);

        return new SePayVerifyResultResponse(
            true, disbursement.Status.ToString(), paymentCode, bankRef, bankRef, disbursement.Amount, disbursement.PaidAt,
            $"Đã đối soát giải ngân thật thành công qua SePay ({matched.BankBrandName} • Mã tham chiếu: {bankRef}).");
    }

    public async Task<bool> ApplyWebhookAsync(
        SePayWebhookPayload payload, string? authorizationHeader, CancellationToken cancellationToken)
    {
        var cfg = options.Value;
        if (!cfg.Enabled || payload.Id <= 0 || payload.TransferAmount <= 0)
        {
            return false;
        }

        if (!string.IsNullOrWhiteSpace(cfg.WebhookApiKey))
        {
            var expected = $"Apikey {cfg.WebhookApiKey.Trim()}";
            if (string.IsNullOrWhiteSpace(authorizationHeader) ||
                !CryptographicOperations.FixedTimeEquals(
                    Encoding.UTF8.GetBytes(expected),
                    Encoding.UTF8.GetBytes(authorizationHeader.Trim())))
            {
                return false;
            }
        }

        var eventId = $"sepay-wh-{payload.Id}";
        var txRef = string.IsNullOrWhiteSpace(payload.ReferenceCode) ? $"SEPAY-{payload.Id}" : payload.ReferenceCode.Trim();
        if (await sePayRepository.HasIpnEventAsync(eventId, txRef, cancellationToken))
        {
            return true;
        }

        var occurredAt = ParseVietnamDateTime(payload.TransactionDate);
        var combinedContent = $"{payload.Code} {payload.Content} {payload.Description}";
        var normalizedContent = NormalizeAlphaNumeric(combinedContent);

        // 1. Check pending FundingOrders (SBFUND... / FUND-...)
        if (!string.Equals(payload.TransferType, "out", StringComparison.OrdinalIgnoreCase))
        {
            var pendingOrders = await sePayRepository.ListPendingFundingOrdersAsync(cancellationToken);
            var matchedOrder = pendingOrders.FirstOrDefault(o =>
                o.Amount == payload.TransferAmount &&
                normalizedContent.Contains(NormalizeAlphaNumeric(o.InvoiceCode), StringComparison.Ordinal));

            if (matchedOrder is not null)
            {
                await ApplyFundingOrderPaymentCoreAsync(matchedOrder, eventId, txRef, occurredAt, cancellationToken);
                return true;
            }
        }

        // 2. Check open Disbursements (SBDISB...)
        var openDisbursements = await sePayRepository.ListOpenDisbursementsTrackedAsync(cancellationToken);
        var matchedDisb = openDisbursements.FirstOrDefault(row =>
            row.Disbursement.Amount == payload.TransferAmount &&
            normalizedContent.Contains(NormalizeAlphaNumeric(BuildDisbursementPaymentCode(row.Disbursement.Id)), StringComparison.Ordinal));

        if (matchedDisb is not null)
        {
            await ApplyDisbursementPaymentCoreAsync(matchedDisb, eventId, txRef, occurredAt, cancellationToken);
            return true;
        }

        // Unmatched bank movement (e.g. unrelated personal transfer) — acknowledge 200 OK so SePay doesn't retry endlessly
        return true;
    }

    public async Task<StudentPayoutAccountDto?> GetStudentPayoutAccountAsync(Guid studentUserId, CancellationToken cancellationToken)
    {
        var studentId = await sePayRepository.FindStudentIdByUserIdAsync(studentUserId, cancellationToken);
        if (!studentId.HasValue) return null;
        var acc = await sePayRepository.GetStudentDefaultPayoutAccountAsync(studentId.Value, cancellationToken);
        return acc is null
            ? null
            : new StudentPayoutAccountDto(acc.Value.BankCode, acc.Value.AccountNumberPlain, acc.Value.AccountNumberLast4, acc.Value.AccountHolderName);
    }

    public async Task<StudentPayoutAccountDto?> UpsertStudentPayoutAccountAsync(
        Guid studentUserId, UpsertStudentPayoutAccountRequest request, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.BankCode) ||
            string.IsNullOrWhiteSpace(request.AccountNumber) ||
            string.IsNullOrWhiteSpace(request.AccountHolderName))
        {
            return null;
        }

        var studentId = await sePayRepository.FindStudentIdByUserIdAsync(studentUserId, cancellationToken);
        if (!studentId.HasValue) return null;

        await sePayRepository.UpsertStudentDefaultPayoutAccountAsync(
            studentId.Value, request.BankCode, request.AccountNumber, request.AccountHolderName, cancellationToken);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return await GetStudentPayoutAccountAsync(studentUserId, cancellationToken);
    }

    public async Task<SePayHealthResponse> CheckHealthAsync(CancellationToken cancellationToken)
    {
        var pub = GetPublicConfig();
        if (!pub.Enabled)
        {
            return new SePayHealthResponse(
                false, false, false, pub.BankCode, pub.AccountNumber, pub.AccountHolderName, pub.TransferPrefix, 0,
                "SePay chưa được bật hoặc thiếu cấu hình ngân hàng/STK.");
        }

        if (sePayApiClient is null || !pub.LiveApiConnected)
        {
            return new SePayHealthResponse(
                true, false, false, pub.BankCode, pub.AccountNumber, pub.AccountHolderName, pub.TransferPrefix, 0,
                "Đã cấu hình VietQR nhưng chưa có SePay ApiToken để đối soát trực tuyến.");
        }

        var result = await sePayApiClient.ListRecentTransactionsDetailedAsync(pub.AccountNumber, 5, cancellationToken);
        return new SePayHealthResponse(
            Enabled: true,
            LiveApiConnected: true,
            Reachable: result.Reachable,
            BankCode: pub.BankCode,
            AccountNumber: pub.AccountNumber,
            AccountHolderName: pub.AccountHolderName,
            TransferPrefix: pub.TransferPrefix,
            RecentTransactionCount: result.Transactions.Count,
            Message: result.Reachable
                ? $"Kết nối SePay Live API thành công ({pub.BankCode} • {pub.AccountNumber}). Đọc được {result.Transactions.Count} giao dịch gần nhất."
                : (result.Error ?? "Không thể kết nối SePay API."));
    }

    public async Task<StudentDisbursementSummaryResponse?> GetStudentDisbursementsAsync(
        Guid studentUserId, CancellationToken cancellationToken)
    {
        var studentId = await sePayRepository.FindStudentIdByUserIdAsync(studentUserId, cancellationToken);
        if (!studentId.HasValue) return null;

        var pub = GetPublicConfig();
        var acc = await sePayRepository.GetStudentDefaultPayoutAccountAsync(studentId.Value, cancellationToken);
        var payoutDto = acc is null
            ? null
            : new StudentPayoutAccountDto(acc.Value.BankCode, acc.Value.AccountNumberPlain, acc.Value.AccountNumberLast4, acc.Value.AccountHolderName);

        var rows = await sePayRepository.ListStudentDisbursementsAsync(studentId.Value, cancellationToken);
        var items = rows.Select(r => MapDisbursement(r, pub)).ToList();
        var totalReceived = rows
            .Where(r => r.Disbursement.Status == DisbursementStatus.PAID)
            .Sum(r => r.Disbursement.Amount);
        var totalPending = rows
            .Where(r => r.Disbursement.Status is DisbursementStatus.ELIGIBLE or DisbursementStatus.PROCESSING)
            .Sum(r => r.Disbursement.Amount);

        return new StudentDisbursementSummaryResponse(
            TotalReceivedAmount: totalReceived,
            TotalPendingAmount: totalPending,
            Currency: "VND",
            PayoutAccount: payoutDto,
            Items: items);
    }

    public async Task<bool> ApplyIpnAsync(SePayIpnRequest request, CancellationToken cancellationToken)
    {
        var gateway = options.Value.PaymentGateway;
        if (!options.Value.Enabled || !IsValidSignature(request, gateway.IpnSecretKey))
        {
            return false;
        }

        await using var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);
        try
        {
            if (await sePayRepository.HasIpnEventAsync(request.EventId, request.TransactionId, cancellationToken))
            {
                await transaction.CommitAsync(cancellationToken);
                return true;
            }

            var order = await sePayRepository.FindFundingOrderByInvoiceAsync(request.InvoiceCode, cancellationToken);
            if (order is null || order.Status != FundingOrderStatus.PENDING_PAYMENT || order.ExpiresAt <= DateTimeOffset.UtcNow ||
                request.Amount != order.Amount || !string.Equals(request.Currency, order.Currency, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(request.Status, "SUCCESS", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            var eventHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{request.EventId}|{request.InvoiceCode}|{request.TransactionId}|{request.Amount}|{request.Currency}|{request.Status}")));
            var ipnEvent = new SePayIpnEvent(request.EventId, request.InvoiceCode, request.TransactionId, request.Amount, request.Currency, request.Status, eventHash, request.OccurredAt);
            if (!order.MarkPaid("SePay", request.TransactionId, request.OccurredAt))
            {
                return false;
            }

            var funding = await sePayRepository.FindProjectFundingAsync(order.ProjectId, cancellationToken);
            if (funding is null)
            {
                funding = new ProjectFunding(order.ProjectId, order.Amount, order.Currency);
                sePayRepository.AddProjectFunding(funding);
            }
            funding.AddFunding(order.Amount);
            sePayRepository.AddSePayIpnEvent(ipnEvent);
            sePayRepository.AddPaymentTransaction(new PaymentTransaction(order.Id, "SePay", request.TransactionId, request.Amount, request.Currency, PaymentTransactionStatus.SUCCEEDED, request.OccurredAt));
            outboxEnqueuer.Enqueue("payment.funding.succeeded", $"{{\"projectId\":\"{order.ProjectId}\",\"orderId\":\"{order.Id}\"}}");

            await NotifyCompanyFundingPaidAsync(order, cancellationToken);

            ipnEvent.MarkApplied();
            await unitOfWork.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return true;
        }
        catch (PersistenceException)
        {
            await transaction.RollbackAsync(cancellationToken);
            return false;
        }
    }

    private async Task ApplyFundingOrderPaymentCoreAsync(
        FundingOrder order,
        string eventId,
        string transactionRef,
        DateTimeOffset occurredAt,
        CancellationToken cancellationToken)
    {
        await using var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);
        if (await sePayRepository.HasIpnEventAsync(eventId, transactionRef, cancellationToken))
        {
            if (order.Status == FundingOrderStatus.PENDING_PAYMENT)
            {
                order.MarkPaid("SePay", transactionRef, occurredAt);
                await unitOfWork.SaveChangesAsync(cancellationToken);
            }
            await transaction.CommitAsync(cancellationToken);
            return;
        }

        if (!order.MarkPaid("SePay", transactionRef, occurredAt))
        {
            await transaction.CommitAsync(cancellationToken);
            return;
        }

        var funding = await sePayRepository.FindProjectFundingAsync(order.ProjectId, cancellationToken);
        if (funding is null)
        {
            var proj = await sePayRepository.GetProjectInfoAsync(order.ProjectId, cancellationToken);
            var reqAmt = proj?.AllowanceAmount > 0 ? proj.AllowanceAmount : order.Amount;
            funding = new ProjectFunding(order.ProjectId, reqAmt, order.Currency);
            sePayRepository.AddProjectFunding(funding);
        }
        funding.AddFunding(order.Amount);

        var eventHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{eventId}|{order.InvoiceCode}|{transactionRef}|{order.Amount}|{order.Currency}|SUCCESS")));
        var ipnEvent = new SePayIpnEvent(eventId, order.InvoiceCode, transactionRef, order.Amount, order.Currency, "SUCCESS", eventHash, occurredAt);
        ipnEvent.MarkApplied();
        sePayRepository.AddSePayIpnEvent(ipnEvent);
        sePayRepository.AddPaymentTransaction(new PaymentTransaction(order.Id, "SePay", transactionRef, order.Amount, order.Currency, PaymentTransactionStatus.SUCCEEDED, occurredAt));
        outboxEnqueuer.Enqueue("payment.funding.succeeded", $"{{\"projectId\":\"{order.ProjectId}\",\"orderId\":\"{order.Id}\"}}");

        await NotifyCompanyFundingPaidAsync(order, cancellationToken);

        await unitOfWork.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    private async Task ApplyDisbursementPaymentCoreAsync(
        SePayDisbursementRow row,
        string eventId,
        string bankReference,
        DateTimeOffset occurredAt,
        CancellationToken cancellationToken)
    {
        var disbursement = row.Disbursement;
        var paymentCode = BuildDisbursementPaymentCode(disbursement.Id);

        await using var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);
        var paidNote = string.IsNullOrWhiteSpace(disbursement.Note)
            ? $"Đã đối soát tự động qua SePay ({paymentCode})"
            : $"{disbursement.Note} • Đã đối soát tự động qua SePay ({paymentCode})";
        if (paidNote.Length > 1000) paidNote = paidNote[..1000];
        var changed = disbursement.MarkPaid(eventId, bankReference, paidNote, occurredAt);
        if (changed)
        {
            if (!await sePayRepository.HasIpnEventAsync(eventId, bankReference, cancellationToken))
            {
                var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{eventId}|{paymentCode}|{bankReference}|{disbursement.Amount}")));
                var ipnEvent = new SePayIpnEvent(eventId, paymentCode, bankReference, disbursement.Amount, disbursement.Currency, "DISBURSED", hash, occurredAt);
                ipnEvent.MarkApplied();
                sePayRepository.AddSePayIpnEvent(ipnEvent);
            }

            notificationWriter?.Add(new NotificationMessage(
                row.StudentUserId,
                "ALLOWANCE_DISBURSED",
                $"Bạn đã nhận giải ngân phụ cấp {disbursement.Amount:N0} {disbursement.Currency} (dự án “{row.ProjectTitle}”)",
                JsonSerializer.Serialize(new
                {
                    projectId = disbursement.ProjectId,
                    projectTitle = row.ProjectTitle,
                    amount = disbursement.Amount,
                    currency = disbursement.Currency,
                    bankReference,
                    url = "/student/my-projects",
                })));

            await unitOfWork.SaveChangesAsync(cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
    }

    private async Task NotifyCompanyFundingPaidAsync(FundingOrder order, CancellationToken cancellationToken)
    {
        if (notificationWriter is null) return;
        var scope = await sePayRepository.GetProjectFundingNotificationScopeAsync(order.ProjectId, cancellationToken);
        if (scope is null) return;

        var payload = JsonSerializer.Serialize(new
        {
            projectId = order.ProjectId,
            projectTitle = scope.Value.ProjectTitle,
            amount = order.Amount,
            currency = order.Currency,
            invoiceCode = order.InvoiceCode,
            url = $"/company/projects/{order.ProjectId}/allowance",
        });
        foreach (var companyUserId in scope.Value.CompanyUserIds)
        {
            notificationWriter.Add(new NotificationMessage(
                companyUserId,
                "FUNDING_ORDER_PAID",
                $"Đã xác nhận nạp quỹ {order.Amount:N0} {order.Currency} cho dự án “{scope.Value.ProjectTitle}”",
                payload));
        }
    }

    private SePayFundingOrderItemResponse MapFundingOrder(FundingOrder order, SePayPublicConfigResponse pub)
    {
        var content = BuildTransferContent(pub.TransferPrefix, order.InvoiceCode);
        var qrUrl = string.IsNullOrWhiteSpace(pub.AccountNumber)
            ? string.Empty
            : BuildSePayQrImageUrl(options.Value.QrImageBaseUrl, pub.BankCode, pub.AccountNumber, order.Amount, content);

        return new SePayFundingOrderItemResponse(
            Id: order.Id,
            ProjectId: order.ProjectId,
            InvoiceCode: order.InvoiceCode,
            TransferContent: content,
            QrImageUrl: qrUrl,
            BankCode: pub.BankCode,
            AccountNumber: pub.AccountNumber,
            AccountHolderName: pub.AccountHolderName,
            Amount: order.Amount,
            Currency: order.Currency,
            Status: order.Status.ToString(),
            Provider: order.Provider,
            ProviderTransactionId: order.ProviderTransactionId,
            CreatedAt: order.CreatedAt,
            ExpiresAt: order.ExpiresAt,
            PaidAt: order.PaidAt);
    }

    private SePayDisbursementItemResponse MapDisbursement(SePayDisbursementRow row, SePayPublicConfigResponse pub)
    {
        var d = row.Disbursement;
        var paymentCode = BuildDisbursementPaymentCode(d.Id);
        // Use Student's registered payout account when available; otherwise use the configured SePay settlement account
        var hasStudentBank = !string.IsNullOrWhiteSpace(row.StudentBankCode) && !string.IsNullOrWhiteSpace(row.StudentAccountNumberPlain);
        var targetBank = hasStudentBank ? row.StudentBankCode! : pub.BankCode;
        var targetAcc = hasStudentBank ? row.StudentAccountNumberPlain! : pub.AccountNumber;
        var targetHolder = hasStudentBank ? (row.StudentAccountHolderName ?? row.StudentName) : pub.AccountHolderName;

        var content = BuildTransferContent(pub.TransferPrefix, paymentCode);
        var qrUrl = string.IsNullOrWhiteSpace(targetAcc)
            ? string.Empty
            : BuildSePayQrImageUrl(options.Value.QrImageBaseUrl, targetBank, targetAcc, d.Amount, content);

        return new SePayDisbursementItemResponse(
            Id: d.Id,
            ProjectId: d.ProjectId,
            ProjectTitle: row.ProjectTitle,
            StudentId: d.StudentId,
            StudentName: row.StudentName,
            StudentCode: row.StudentCode,
            PaymentCode: paymentCode,
            TransferContent: content,
            QrImageUrl: qrUrl,
            BankCode: targetBank,
            AccountNumber: targetAcc,
            AccountHolderName: targetHolder,
            Amount: d.Amount,
            Currency: d.Currency,
            Status: d.Status.ToString(),
            BankReference: d.BankReference,
            Note: d.Note,
            CreatedAt: d.CreatedAt,
            PaidAt: d.PaidAt);
    }

    public static string BuildDisbursementPaymentCode(Guid disbursementId) =>
        $"SBDISB{disbursementId.ToString("N")[..10].ToUpperInvariant()}";

    private static string BuildTransferContent(string? prefix, string code) =>
        string.IsNullOrWhiteSpace(prefix) ? code : $"{prefix.Trim().ToUpperInvariant()} {code}";

    private static string BuildSePayQrImageUrl(string? qrBaseUrl, string bankCode, string accountNumber, long? amount, string description)
    {
        var baseUrl = string.IsNullOrWhiteSpace(qrBaseUrl) ? "https://qr.sepay.vn/img" : qrBaseUrl.TrimEnd('/');
        var sb = new StringBuilder($"{baseUrl}?acc={Uri.EscapeDataString(accountNumber)}&bank={Uri.EscapeDataString(bankCode)}");
        if (amount.HasValue && amount.Value > 0)
        {
            sb.Append($"&amount={amount.Value}");
        }
        if (!string.IsNullOrWhiteSpace(description))
        {
            sb.Append($"&des={Uri.EscapeDataString(description)}");
        }
        return sb.ToString();
    }

    private static string NormalizeAlphaNumeric(string? value) =>
        string.IsNullOrWhiteSpace(value) ? string.Empty : NonAlphaNumericRegex().Replace(value.ToUpperInvariant(), string.Empty);

    private static bool ContainsToken(string? haystack, string normalizedNeedle) =>
        !string.IsNullOrWhiteSpace(haystack) &&
        !string.IsNullOrWhiteSpace(normalizedNeedle) &&
        NormalizeAlphaNumeric(haystack).Contains(normalizedNeedle, StringComparison.Ordinal);

    private static DateTimeOffset ParseVietnamDateTime(string? raw)
    {
        if (!string.IsNullOrWhiteSpace(raw) &&
            DateTime.TryParseExact(raw.Trim(), "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt))
        {
            return new DateTimeOffset(dt, TimeSpan.FromHours(7));
        }
        return DateTimeOffset.UtcNow;
    }

    private static bool IsValidSignature(SePayIpnRequest request, string? secret) =>
        !string.IsNullOrWhiteSpace(secret) && CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(Sign($"{request.EventId}|{request.InvoiceCode}|{request.TransactionId}|{request.Amount}|{request.Currency}|{request.Status}|{request.OccurredAt:O}", secret)),
            Encoding.UTF8.GetBytes(request.Signature));

    private static string Sign(string payload, string secret) =>
        Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(payload)));

    [GeneratedRegex("[^A-Z0-9]")]
    private static partial Regex NonAlphaNumericRegex();
}
