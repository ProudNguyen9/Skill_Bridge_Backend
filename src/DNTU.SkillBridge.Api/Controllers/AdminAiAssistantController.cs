using Asp.Versioning;
using DNTU.SkillBridge.Api.Security;
using DNTU.SkillBridge.Application.AiAssistant;
using DNTU.SkillBridge.Application.AiAssistant.Services;
using DNTU.SkillBridge.Application.Common;
using DNTU.SkillBridge.Application.Common.Security;
using DNTU.SkillBridge.Domain.Identity;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace DNTU.SkillBridge.Api.Controllers;

[ApiController]
[ApiVersion("1.0")]
[Route("api/v1/admin/ai-assistant")]
[Authorize(Policy = "permission:" + PermissionNames.AdminSettingsManage)]
[Produces("application/json")]
public sealed class AdminAiAssistantController(
    IAdminAiAssistantService adminAiService,
    ICurrentUser currentUser) : ControllerBase
{
    [HttpGet("config")]
    [ProducesResponseType(typeof(ApiResponse<AdminAiSystemConfigResponse>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<AdminAiSystemConfigResponse>>> GetConfig(CancellationToken cancellationToken) =>
        Ok(new ApiResponse<AdminAiSystemConfigResponse>(await adminAiService.GetConfigAsync(cancellationToken)));

    [HttpPut("config")]
    [ProducesResponseType(typeof(ApiResponse<AdminAiSystemConfigResponse>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<AdminAiSystemConfigResponse>>> UpdateConfig(
        [FromBody] UpdateAdminAiSystemConfigRequest request,
        CancellationToken cancellationToken) =>
        Ok(new ApiResponse<AdminAiSystemConfigResponse>(await adminAiService.UpdateConfigAsync(currentUser.UserId!.Value, request, cancellationToken)));

    [HttpGet("keys")]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyCollection<AdminAiApiKeyResponse>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyCollection<AdminAiApiKeyResponse>>>> ListKeys(CancellationToken cancellationToken) =>
        Ok(new ApiResponse<IReadOnlyCollection<AdminAiApiKeyResponse>>(await adminAiService.ListKeysAsync(cancellationToken)));

    [HttpPost("keys")]
    [ProducesResponseType(typeof(ApiResponse<AdminAiApiKeyResponse>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<AdminAiApiKeyResponse>>> CreateKey(
        [FromBody] CreateAdminAiApiKeyRequest request,
        CancellationToken cancellationToken)
    {
        try
        {
            return Ok(new ApiResponse<AdminAiApiKeyResponse>(await adminAiService.CreateKeyAsync(currentUser.UserId!.Value, request, cancellationToken)));
        }
        catch (ArgumentException ex)
        {
            return Problem(title: "AI_KEY_INVALID", detail: ex.Message, statusCode: StatusCodes.Status400BadRequest);
        }
    }

    [HttpPatch("keys/{keyId:guid}")]
    [ProducesResponseType(typeof(ApiResponse<AdminAiApiKeyResponse>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<AdminAiApiKeyResponse>>> UpdateKey(
        Guid keyId,
        [FromBody] UpdateAdminAiApiKeyRequest request,
        CancellationToken cancellationToken)
    {
        var updated = await adminAiService.UpdateKeyAsync(currentUser.UserId!.Value, keyId, request, cancellationToken);
        return updated is null ? NotFound() : Ok(new ApiResponse<AdminAiApiKeyResponse>(updated));
    }

    [HttpDelete("keys/{keyId:guid}")]
    public async Task<IActionResult> DeleteKey(Guid keyId, CancellationToken cancellationToken) =>
        await adminAiService.DeleteKeyAsync(currentUser.UserId!.Value, keyId, cancellationToken) ? NoContent() : NotFound();

    [HttpPost("keys/{keyId:guid}/test")]
    [ProducesResponseType(typeof(ApiResponse<AdminAiApiKeyTestResponse>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<AdminAiApiKeyTestResponse>>> TestKey(
        Guid keyId,
        [FromQuery] string? modelId,
        CancellationToken cancellationToken)
    {
        var result = await adminAiService.TestKeyAsync(keyId, modelId, cancellationToken);
        return result is null ? NotFound() : Ok(new ApiResponse<AdminAiApiKeyTestResponse>(result));
    }

    [HttpPost("keys/{keyId:guid}/discover-models")]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyCollection<DiscoveredProviderModelResponse>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyCollection<DiscoveredProviderModelResponse>>>> DiscoverModels(
        Guid keyId,
        CancellationToken cancellationToken)
    {
        try
        {
            var list = await adminAiService.DiscoverModelsForKeyAsync(keyId, cancellationToken);
            return list is null ? NotFound() : Ok(new ApiResponse<IReadOnlyCollection<DiscoveredProviderModelResponse>>(list));
        }
        catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException)
        {
            return Problem(title: "AI_DISCOVER_MODELS_FAILED", detail: ex.Message, statusCode: StatusCodes.Status400BadRequest);
        }
    }

    [HttpGet("models")]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyCollection<AdminAiModelProfileResponse>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyCollection<AdminAiModelProfileResponse>>>> ListModels(CancellationToken cancellationToken) =>
        Ok(new ApiResponse<IReadOnlyCollection<AdminAiModelProfileResponse>>(await adminAiService.ListModelsAsync(cancellationToken)));

    [HttpPost("models")]
    [ProducesResponseType(typeof(ApiResponse<AdminAiModelProfileResponse>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<AdminAiModelProfileResponse>>> UpsertModel(
        [FromBody] UpsertAdminAiModelProfileRequest request,
        CancellationToken cancellationToken) =>
        Ok(new ApiResponse<AdminAiModelProfileResponse>(await adminAiService.UpsertModelAsync(currentUser.UserId!.Value, null, request, cancellationToken)));

    [HttpPut("models/{id:guid}")]
    [ProducesResponseType(typeof(ApiResponse<AdminAiModelProfileResponse>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<AdminAiModelProfileResponse>>> UpdateModel(
        Guid id,
        [FromBody] UpsertAdminAiModelProfileRequest request,
        CancellationToken cancellationToken) =>
        Ok(new ApiResponse<AdminAiModelProfileResponse>(await adminAiService.UpsertModelAsync(currentUser.UserId!.Value, id, request, cancellationToken)));

    [HttpDelete("models/{id:guid}")]
    public async Task<IActionResult> DeleteModel(Guid id, CancellationToken cancellationToken) =>
        await adminAiService.DeleteModelAsync(currentUser.UserId!.Value, id, cancellationToken) ? NoContent() : NotFound();

    [HttpGet("analytics")]
    [ProducesResponseType(typeof(ApiResponse<AdminAiAnalyticsResponse>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<AdminAiAnalyticsResponse>>> GetAnalytics(CancellationToken cancellationToken) =>
        Ok(new ApiResponse<AdminAiAnalyticsResponse>(await adminAiService.GetAnalyticsAsync(cancellationToken)));
}
