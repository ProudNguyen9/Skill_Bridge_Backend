using System.Globalization;
using System.Net.Http.Headers;
using System.Text.Json;
using DNTU.SkillBridge.Application.Common.Options;
using DNTU.SkillBridge.Application.SePay;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace DNTU.SkillBridge.Infrastructure.Integrations;

/// <summary>Live SePay User API client (https://my.sepay.vn/userapi/transactions/list) for real-time bank transfer verification.</summary>
public sealed class SePayUserApiClient(
    HttpClient httpClient,
    IOptions<SePayOptions> options,
    ILogger<SePayUserApiClient> logger) : ISePayApiClient
{
    public async Task<IReadOnlyList<SePayUserTransactionItem>> ListRecentTransactionsAsync(
        string? accountNumber,
        int limit,
        CancellationToken cancellationToken)
    {
        var detailed = await ListRecentTransactionsDetailedAsync(accountNumber, limit, cancellationToken);
        return detailed.Transactions;
    }

    public async Task<SePayApiTransactionsResult> ListRecentTransactionsDetailedAsync(
        string? accountNumber,
        int limit,
        CancellationToken cancellationToken)
    {
        var cfg = options.Value;
        if (!cfg.Enabled || string.IsNullOrWhiteSpace(cfg.ApiToken))
        {
            return new SePayApiTransactionsResult(false, null, [], "Chưa cấu hình SePay ApiToken.");
        }

        var baseUrl = string.IsNullOrWhiteSpace(cfg.UserApiBaseUrl)
            ? "https://my.sepay.vn/userapi"
            : cfg.UserApiBaseUrl.TrimEnd('/');
        var clampedLimit = Math.Clamp(limit, 1, 50);
        var query = string.IsNullOrWhiteSpace(accountNumber)
            ? $"?limit={clampedLimit}"
            : $"?account_number={Uri.EscapeDataString(accountNumber.Trim())}&limit={clampedLimit}";

        using var request = new HttpRequestMessage(HttpMethod.Get, $"{baseUrl}/transactions/list{query}");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", cfg.ApiToken.Trim());
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

        try
        {
            using var response = await httpClient.SendAsync(request, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                var status = (int)response.StatusCode;
                logger.LogWarning("SePay transactions API returned status {StatusCode}", status);
                var msg = status switch
                {
                    401 or 403 => $"SePay API từ chối xác thực (HTTP {status}). Vui lòng kiểm tra SePay__ApiToken.",
                    429 => "SePay API đang giới hạn tần suất gọi (HTTP 429). Vui lòng chờ vài giây rồi thử lại.",
                    _ => $"SePay API trả về lỗi HTTP {status}."
                };
                return new SePayApiTransactionsResult(false, status, [], msg);
            }

            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
            if (!doc.RootElement.TryGetProperty("transactions", out var txArray) || txArray.ValueKind != JsonValueKind.Array)
            {
                return new SePayApiTransactionsResult(true, (int)response.StatusCode, [], null);
            }

            var items = new List<SePayUserTransactionItem>();
            foreach (var el in txArray.EnumerateArray())
            {
                var id = GetString(el, "id");
                if (string.IsNullOrWhiteSpace(id)) continue;

                items.Add(new SePayUserTransactionItem(
                    Id: id,
                    BankBrandName: GetString(el, "bank_brand_name"),
                    AccountNumber: GetString(el, "account_number"),
                    TransactionDate: GetString(el, "transaction_date"),
                    AmountIn: ParseVndAmount(GetString(el, "amount_in")),
                    AmountOut: ParseVndAmount(GetString(el, "amount_out")),
                    TransactionContent: GetString(el, "transaction_content"),
                    ReferenceNumber: NullIfEmpty(GetString(el, "reference_number")),
                    Code: NullIfEmpty(GetString(el, "code"))));
            }

            return new SePayApiTransactionsResult(true, (int)response.StatusCode, items, null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Failed to query SePay User API transactions list.");
            return new SePayApiTransactionsResult(false, null, [], "Không thể kết nối tới máy chủ SePay API (timeout hoặc lỗi mạng).");
        }
    }

    private static string GetString(JsonElement el, string prop)
    {
        if (!el.TryGetProperty(prop, out var v)) return string.Empty;
        return v.ValueKind switch
        {
            JsonValueKind.String => v.GetString() ?? string.Empty,
            JsonValueKind.Number => v.GetRawText(),
            _ => string.Empty,
        };
    }

    private static string? NullIfEmpty(string value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static long ParseVndAmount(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return 0;
        if (decimal.TryParse(raw.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out var dec))
        {
            return (long)Math.Round(dec, MidpointRounding.AwayFromZero);
        }
        return 0;
    }
}
