using System.Text.Json;
using DNTU.SkillBridge.Application.Abstractions;
using DNTU.SkillBridge.Application.Administration;
using DNTU.SkillBridge.Application.AiAssistant.Abstractions;
using DNTU.SkillBridge.Application.AiAssistant.Tools;
using DNTU.SkillBridge.Application.Common.Security;
using DNTU.SkillBridge.Domain.Administration;
using Microsoft.AspNetCore.Mvc;

namespace DNTU.SkillBridge.Api.Middleware;

public sealed class AiAgentRequestGuardMiddleware(RequestDelegate next)
{
    public const string RunHeaderName = "X-Ai-Agent-Run";

    private static readonly HashSet<string> SafeMethods = new(StringComparer.OrdinalIgnoreCase)
    {
        HttpMethods.Get,
        HttpMethods.Head,
        HttpMethods.Options,
    };

    public async Task InvokeAsync(
        HttpContext context,
        ICurrentUser currentUser,
        IAiAssistantRepository aiRepository,
        IAdministrationRepository administrationRepository,
        IUnitOfWork unitOfWork)
    {
        if (!context.Request.Headers.TryGetValue(RunHeaderName, out var values))
        {
            await next(context);
            return;
        }

        var rawHeader = values.FirstOrDefault()?.Trim();
        if (string.IsNullOrWhiteSpace(rawHeader))
        {
            await next(context);
            return;
        }

        if (!currentUser.IsAuthenticated || !currentUser.UserId.HasValue)
        {
            await WriteForbiddenProblemAsync(context, "AI_AGENT_GUARD_UNAUTHENTICATED", "Cần đăng nhập hợp lệ để AI thực thi thao tác.");
            return;
        }

        if (!Guid.TryParse(rawHeader, out var runId))
        {
            await WriteForbiddenProblemAsync(context, "AI_AGENT_GUARD_INVALID_RUN", "Mã lượt chạy AI không hợp lệ.");
            return;
        }

        var path = context.Request.Path.Value ?? "/";
        if (AiAgentSafetyRules.IsForbiddenApiRequest(context.Request.Method, path))
        {
            await WriteForbiddenProblemAsync(
                context,
                "AI_AGENT_FORBIDDEN_ENDPOINT",
                "Đường dẫn này thuộc vùng cấm đối với chế độ AI tự thao tác; người dùng cần tự thực hiện.");
            return;
        }

        var run = await aiRepository.GetAgentRunAsync(runId, context.RequestAborted);
        if (run is null || run.UserId != currentUser.UserId.Value || !run.IsActiveForGuard(DateTimeOffset.UtcNow))
        {
            await WriteForbiddenProblemAsync(
                context,
                "AI_AGENT_RUN_INACTIVE",
                "Lượt chạy AI không tồn tại, không thuộc bạn hoặc đã kết thúc/hết hạn.");
            return;
        }

        await next(context);

        var isMutating = !SafeMethods.Contains(context.Request.Method);
        var isAiControlEndpoint = path.StartsWith("/api/v1/ai-assistant/", StringComparison.OrdinalIgnoreCase);
        if (isMutating && !isAiControlEndpoint)
        {
            administrationRepository.AddAuditLog(new AuditLog(
                currentUser.UserId.Value,
                AuditActions.AiAgentUiMutation,
                "AiAgentRun",
                run.Id.ToString(),
                currentUser.CompanyId,
                null,
                context.TraceIdentifier,
                null,
                context.Request.Headers.UserAgent.FirstOrDefault(),
                JsonSerializer.Serialize(new
                {
                    method = context.Request.Method,
                    path,
                    statusCode = context.Response.StatusCode,
                }),
                DateTimeOffset.UtcNow));

            await unitOfWork.SaveChangesAsync(CancellationToken.None);
        }
    }

    private static async Task WriteForbiddenProblemAsync(HttpContext context, string title, string detail)
    {
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        context.Response.ContentType = "application/problem+json";
        await context.Response.WriteAsJsonAsync(new ProblemDetails
        {
            Status = StatusCodes.Status403Forbidden,
            Title = title,
            Detail = detail,
        });
    }
}
