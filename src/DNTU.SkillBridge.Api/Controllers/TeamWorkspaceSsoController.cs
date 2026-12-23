using System.Net.Http.Json;
using Asp.Versioning;
using DNTU.SkillBridge.Application.Common;
using DNTU.SkillBridge.Application.Common.Security;
using DNTU.SkillBridge.Infrastructure.Workspaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace DNTU.SkillBridge.Api.Controllers;

public sealed record TeamWorkspaceSsoRequest(
    string RefreshToken,
    Guid? SessionId = null,
    string? RedirectPath = null);

public sealed record TeamWorkspaceSsoResponse(string Url);

[ApiController]
[ApiVersion("1.0")]
[Route("api/v1/auth")]
[Produces("application/json")]
public sealed class TeamWorkspaceSsoController(
    ICurrentUser currentUser,
    IHttpClientFactory httpClientFactory,
    IConfiguration configuration,
    ILogger<TeamWorkspaceSsoController> logger) : ControllerBase
{
    private sealed record TicketDto(string Code);

    [HttpPost("teamworkspace-sso")]
    [Authorize]
    [ProducesResponseType(typeof(ApiResponse<TeamWorkspaceSsoResponse>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status503ServiceUnavailable)]
    public async Task<ActionResult<ApiResponse<TeamWorkspaceSsoResponse>>> CreateSsoUrl(
        [FromBody] TeamWorkspaceSsoRequest request,
        CancellationToken ct)
    {
        if (currentUser.UserId is not { } userId)
            return Unauthorized();

        var authHeader = Request.Headers.Authorization.ToString();
        if (!authHeader.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
            return Unauthorized();

        var accessToken = authHeader["Bearer ".Length..].Trim();
        if (string.IsNullOrWhiteSpace(accessToken) || string.IsNullOrWhiteSpace(request.RefreshToken))
            return Unauthorized();

        var serviceKey = configuration["Integration:ServiceKey"] ?? "";
        var twInternalBaseUrl = (configuration["Integration:TeamWorkspaceBaseUrl"] ?? "http://localhost:5215").TrimEnd('/');
        var twPublicBaseUrl = (configuration["Integration:TeamWorkspacePublicUrl"] ?? "http://localhost:5174").TrimEnd('/');

        if (string.IsNullOrWhiteSpace(serviceKey))
        {
            logger.LogError("Integration:ServiceKey is missing; cannot create TeamWorkspace SSO ticket.");
            return StatusCode(StatusCodes.Status503ServiceUnavailable);
        }

        var safePath = SanitizeRedirectPath(request.RedirectPath);

        try
        {
            var client = httpClientFactory.CreateClient(TeamWorkspaceForwarder.HttpClientName);
            using var msg = new HttpRequestMessage(HttpMethod.Post, $"{twInternalBaseUrl}/internal/v1/skillbridge/sso-tickets");
            msg.Headers.TryAddWithoutValidation("X-Service-Key", serviceKey);
            msg.Content = JsonContent.Create(new
            {
                userId,
                accessToken,
                refreshToken = request.RefreshToken,
                sessionId = request.SessionId,
                redirectPath = safePath,
            });

            using var resp = await client.SendAsync(msg, ct);
            if (!resp.IsSuccessStatusCode)
            {
                logger.LogWarning("Failed to issue TeamWorkspace SSO ticket: {Status}", resp.StatusCode);
                return StatusCode(StatusCodes.Status503ServiceUnavailable);
            }

            var dto = await resp.Content.ReadFromJsonAsync<TicketDto>(cancellationToken: ct);
            if (dto is null || string.IsNullOrWhiteSpace(dto.Code))
                return StatusCode(StatusCodes.Status503ServiceUnavailable);

            var url = $"{twPublicBaseUrl}/sso?code={Uri.EscapeDataString(dto.Code)}";
            return Ok(new ApiResponse<TeamWorkspaceSsoResponse>(new TeamWorkspaceSsoResponse(url)));
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "TeamWorkspace unreachable while creating SSO ticket.");
            return StatusCode(StatusCodes.Status503ServiceUnavailable);
        }
    }

    private static string SanitizeRedirectPath(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "/";
        var trimmed = raw.Trim();
        if (!trimmed.StartsWith('/') || trimmed.StartsWith("//", StringComparison.Ordinal)) return "/";
        if (trimmed.Contains('\\') || trimmed.Contains('\r') || trimmed.Contains('\n')) return "/";
        return trimmed;
    }
}
