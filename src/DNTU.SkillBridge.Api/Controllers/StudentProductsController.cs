using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using Asp.Versioning;
using DNTU.SkillBridge.Application.Abstractions;
using DNTU.SkillBridge.Application.Administration;
using DNTU.SkillBridge.Application.Common;
using DNTU.SkillBridge.Application.Common.Security;
using DNTU.SkillBridge.Application.Notifications;
using DNTU.SkillBridge.Domain.Administration;
using DNTU.SkillBridge.Domain.Identity;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Caching.Distributed;

namespace DNTU.SkillBridge.Api.Controllers;

[ApiController]
[ApiVersion("1.0")]
[Route("api/v1")]
[Produces("application/json")]
public sealed class StudentProductsController(
    IAdministrationRepository administrationRepository,
    IUnitOfWork unitOfWork,
    INotificationWriter notificationWriter,
    ICurrentUser currentUser,
    IDistributedCache cache,
    ILogger<StudentProductsController>? logger = null) : ControllerBase
{
    private const string CatalogCacheKey = "student-products:catalog";
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    [HttpGet("student-products")]
    [AllowAnonymous]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<StudentProductsDefaultPayload.ProductDto>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<StudentProductsDefaultPayload.ProductDto>>>> List(CancellationToken cancellationToken)
    {
        var products = await LoadCatalogWithCountsAsync(cancellationToken);
        return Ok(new ApiResponse<IReadOnlyList<StudentProductsDefaultPayload.ProductDto>>(products));
    }

    [HttpGet("student-products/{slug}")]
    [AllowAnonymous]
    [ProducesResponseType(typeof(ApiResponse<StudentProductsDefaultPayload.ProductDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<ApiResponse<StudentProductsDefaultPayload.ProductDto>>> GetBySlug(string slug, CancellationToken cancellationToken)
    {
        var products = await LoadCatalogWithCountsAsync(cancellationToken);
        var match = products.FirstOrDefault(p => string.Equals(p.Slug, slug, StringComparison.OrdinalIgnoreCase));
        return match is null ? NotFound() : Ok(new ApiResponse<StudentProductsDefaultPayload.ProductDto>(match));
    }

    [HttpPost("student-products/{slug}/inquiries")]
    [AllowAnonymous]
    [EnableRateLimiting("register")]
    [ProducesResponseType(typeof(ApiResponse<StudentProductInquiryRecord>), StatusCodes.Status201Created)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<ApiResponse<StudentProductInquiryRecord>>> CreateInquiry(
        string slug,
        [FromBody] CreateStudentProductInquiryRequest request,
        CancellationToken cancellationToken)
    {
        var products = await LoadCatalogWithCountsAsync(cancellationToken);
        var product = products.FirstOrDefault(p => string.Equals(p.Slug, slug, StringComparison.OrdinalIgnoreCase));
        if (product is null)
        {
            return NotFound(new { message = "Không tìm thấy sản phẩm sinh viên." });
        }

        var inquiry = new StudentProductInquiryRecord(
            Guid.CreateVersion7(),
            product.Slug,
            product.Title,
            request.Intent.Trim(),
            request.FullName.Trim(),
            request.Company.Trim(),
            request.Email.Trim(),
            string.IsNullOrWhiteSpace(request.Message) ? null : request.Message.Trim(),
            DateTimeOffset.UtcNow,
            currentUser.IsAuthenticated ? currentUser.UserId : null);

        var setting = await administrationRepository.FindPolicyForUpdateAsync(StudentProductsDefaultPayload.InquiriesCategoryKey, cancellationToken);
        var list = ParseInquiries(setting?.SettingsJson);
        list.Insert(0, inquiry);
        if (list.Count > 500)
        {
            list.RemoveRange(500, list.Count - 500);
        }

        var serialized = JsonSerializer.Serialize(list, JsonOptions);
        if (setting is null)
        {
            administrationRepository.AddPolicy(new AdminPolicySetting(StudentProductsDefaultPayload.InquiriesCategoryKey, serialized));
        }
        else
        {
            setting.Update(serialized);
        }

        var adminUserIds = await administrationRepository.ListActiveUserIdsByRolesAsync([RoleNames.Admin, RoleNames.SuperAdmin], cancellationToken);
        foreach (var adminUserId in adminUserIds)
        {
            notificationWriter.Add(new NotificationMessage(
                adminUserId,
                "STUDENT_PRODUCT_INQUIRY",
                $"Yêu cầu nhận sản phẩm: {product.Title} ({inquiry.Company})",
                JsonSerializer.Serialize(new
                {
                    inquiryId = inquiry.Id,
                    productSlug = product.Slug,
                    company = inquiry.Company,
                    email = inquiry.Email,
                    intent = inquiry.Intent,
                    url = $"/products/{product.Slug}"
                }, JsonOptions)));
        }

        await unitOfWork.SaveChangesAsync(cancellationToken);
        await cache.RemoveAsync(CatalogCacheKey, cancellationToken);

        return CreatedAtAction(nameof(GetBySlug), new { slug = product.Slug }, new ApiResponse<StudentProductInquiryRecord>(inquiry));
    }

    [HttpGet("admin/student-products/inquiries")]
    [Authorize(Roles = "ADMIN,SUPER_ADMIN")]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<StudentProductInquiryRecord>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<StudentProductInquiryRecord>>>> ListInquiries(CancellationToken cancellationToken)
    {
        var setting = await administrationRepository.FindPolicyAsync(StudentProductsDefaultPayload.InquiriesCategoryKey, cancellationToken);
        var list = ParseInquiries(setting?.SettingsJson);
        return Ok(new ApiResponse<IReadOnlyList<StudentProductInquiryRecord>>(list));
    }

    private async Task<IReadOnlyList<StudentProductsDefaultPayload.ProductDto>> LoadCatalogWithCountsAsync(CancellationToken cancellationToken)
    {
        var cached = await cache.GetStringAsync(CatalogCacheKey, cancellationToken);
        if (!string.IsNullOrWhiteSpace(cached))
        {
            var fromCache = JsonSerializer.Deserialize<List<StudentProductsDefaultPayload.ProductDto>>(cached, JsonOptions);
            if (fromCache is { Count: > 0 })
            {
                return fromCache;
            }
        }

        var catalogPolicy = await administrationRepository.FindPolicyAsync(StudentProductsDefaultPayload.CatalogCategoryKey, cancellationToken);
        if (catalogPolicy is null || string.IsNullOrWhiteSpace(catalogPolicy.SettingsJson))
        {
            var tracked = await administrationRepository.FindPolicyForUpdateAsync(StudentProductsDefaultPayload.CatalogCategoryKey, cancellationToken);
            if (tracked is null)
            {
                tracked = new AdminPolicySetting(StudentProductsDefaultPayload.CatalogCategoryKey, StudentProductsDefaultPayload.CatalogJson);
                administrationRepository.AddPolicy(tracked);
                try
                {
                    await unitOfWork.SaveChangesAsync(cancellationToken);
                }
                catch (Exception ex)
                {
                    logger?.LogDebug(ex, "Concurrent seed race while initializing student products catalog; falling back to read.");
                }
            }
            catalogPolicy = await administrationRepository.FindPolicyAsync(StudentProductsDefaultPayload.CatalogCategoryKey, cancellationToken);
        }

        var baseProducts = string.IsNullOrWhiteSpace(catalogPolicy?.SettingsJson)
            ? StudentProductsDefaultPayload.DefaultProducts.ToList()
            : JsonSerializer.Deserialize<List<StudentProductsDefaultPayload.ProductDto>>(catalogPolicy.SettingsJson, JsonOptions)
              ?? StudentProductsDefaultPayload.DefaultProducts.ToList();

        var inquiriesSetting = await administrationRepository.FindPolicyAsync(StudentProductsDefaultPayload.InquiriesCategoryKey, cancellationToken);
        var inquiryCounts = ParseInquiries(inquiriesSetting?.SettingsJson)
            .GroupBy(i => i.ProductSlug, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);

        var merged = baseProducts
            .Select(p => inquiryCounts.TryGetValue(p.Slug, out var extra)
                ? p with { InterestCount = p.InterestCount + extra }
                : p)
            .ToList();

        await cache.SetStringAsync(
            CatalogCacheKey,
            JsonSerializer.Serialize(merged, JsonOptions),
            new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(5) },
            cancellationToken);

        return merged;
    }

    private static List<StudentProductInquiryRecord> ParseInquiries(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];
        try
        {
            return JsonSerializer.Deserialize<List<StudentProductInquiryRecord>>(json, JsonOptions) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }
}

public sealed class CreateStudentProductInquiryRequest
{
    [Required, StringLength(40, MinimumLength = 2)]
    public string Intent { get; init; } = "purchase";

    [Required, StringLength(150, MinimumLength = 2)]
    public string FullName { get; init; } = string.Empty;

    [Required, StringLength(200, MinimumLength = 2)]
    public string Company { get; init; } = string.Empty;

    [Required, EmailAddress, StringLength(320)]
    public string Email { get; init; } = string.Empty;

    [StringLength(2000)]
    public string? Message { get; init; }
}

public sealed record StudentProductInquiryRecord(
    Guid Id,
    string ProductSlug,
    string ProductTitle,
    string Intent,
    string FullName,
    string Company,
    string Email,
    string? Message,
    DateTimeOffset CreatedAt,
    Guid? RequesterUserId);
