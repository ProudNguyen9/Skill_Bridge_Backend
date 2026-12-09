using System.Text.Json;
using DNTU.SkillBridge.Application.Common.Security;

namespace DNTU.SkillBridge.Application.AiAssistant.Tools;

public sealed record AiToolRuntimeContext(
    Guid? SessionId,
    string ActorRole,
    string? ClientRoute,
    bool EnableUiActions);

public sealed record AiToolExecutionResult(
    bool Success,
    string ResultJson,
    IReadOnlyCollection<AiUiActionCommand>? UiActions = null,
    IReadOnlyCollection<AiInteractiveCardPayload>? Cards = null,
    IReadOnlyCollection<string>? Suggestions = null,
    bool MutatedDomain = false);

public sealed record AiPendingActionPreview(
    string Title,
    string Summary,
    string RiskLevel,
    JsonElement DiffPreview);

public interface IAiTool
{
    string Name { get; }
    string Description { get; }
    JsonElement ParameterSchema { get; }
    bool RequiresConfirmation { get; }
    bool IsDeepReasoningPreferred { get; }
    bool IsClientExecuted => false;

    bool IsAuthorized(ICurrentUser currentUser);

    Task<AiToolExecutionResult> ExecuteAsync(
        JsonElement args,
        ICurrentUser currentUser,
        AiToolRuntimeContext context,
        CancellationToken cancellationToken);

    Task<AiPendingActionPreview?> BuildPendingPreviewAsync(
        JsonElement args,
        ICurrentUser currentUser,
        CancellationToken cancellationToken) =>
        Task.FromResult<AiPendingActionPreview?>(null);
}

internal static class AiToolSchemaHelper
{
    public static JsonElement ParseSchema(string json) => JsonSerializer.Deserialize<JsonElement>(json);

    public static string? GetString(JsonElement obj, string prop)
    {
        if (obj.ValueKind != JsonValueKind.Object) return null;
        if (!obj.TryGetProperty(prop, out var val)) return null;
        return val.ValueKind == JsonValueKind.String ? val.GetString()?.Trim() : val.ToString();
    }

    public static Guid? GetGuid(JsonElement obj, string prop)
    {
        var raw = GetString(obj, prop);
        return Guid.TryParse(raw, out var g) ? g : null;
    }

    public static int? GetInt(JsonElement obj, string prop)
    {
        if (obj.ValueKind != JsonValueKind.Object || !obj.TryGetProperty(prop, out var val)) return null;
        if (val.ValueKind == JsonValueKind.Number && val.TryGetInt32(out var num)) return num;
        return int.TryParse(val.ToString(), out var parsed) ? parsed : null;
    }

    public static bool? GetBool(JsonElement obj, string prop)
    {
        if (obj.ValueKind != JsonValueKind.Object || !obj.TryGetProperty(prop, out var val)) return null;
        if (val.ValueKind == JsonValueKind.True) return true;
        if (val.ValueKind == JsonValueKind.False) return false;
        return bool.TryParse(val.ToString(), out var parsed) ? parsed : null;
    }

    public static decimal? GetDecimal(JsonElement obj, string prop)
    {
        if (obj.ValueKind != JsonValueKind.Object || !obj.TryGetProperty(prop, out var val)) return null;
        if (val.ValueKind == JsonValueKind.Number && val.TryGetDecimal(out var dec)) return dec;
        return decimal.TryParse(val.ToString(), out var parsed) ? parsed : null;
    }

    private static readonly JsonSerializerOptions CamelOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    public static string Serialize(object data) => JsonSerializer.Serialize(data, CamelOptions);

    public static JsonElement SerializeElement(object data) => JsonSerializer.SerializeToElement(data, CamelOptions);
}
