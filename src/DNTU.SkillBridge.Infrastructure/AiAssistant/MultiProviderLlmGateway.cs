using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using DNTU.SkillBridge.Application.AiAssistant;
using DNTU.SkillBridge.Application.AiAssistant.Abstractions;
using DNTU.SkillBridge.Domain.AiAssistant;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace DNTU.SkillBridge.Infrastructure.AiAssistant;

public sealed class MultiProviderLlmGateway(
    IHttpClientFactory httpClientFactory,
    IAiAssistantRepository aiRepository,
    IAiSecretEncryptionService secretProtector,
    IConfiguration configuration,
    ILogger<MultiProviderLlmGateway> logger) : ILlmGateway
{
    public const string HttpClientName = "AiLlmGateway";

    public async IAsyncEnumerable<LlmStreamChunk> StreamCompletionAsync(
        LlmCompletionRequest request,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var candidates = await ResolveCandidateKeysAsync(request.Model.Provider, cancellationToken);
        if (candidates.Count == 0)
        {
            throw new InvalidOperationException($"Chưa có API Key hoạt động cho nhà cung cấp {request.Model.Provider}. Vui lòng cấu hình trong Admin → Trợ lý AI.");
        }

        Exception? lastError = null;
        foreach (var candidate in candidates)
        {
            var stopwatch = Stopwatch.StartNew();
            var yieldedAnyChunk = false;
            var totalTokens = 0;

            var enumerator = StreamWithCandidateAsync(request, candidate, cancellationToken)
                .GetAsyncEnumerator(cancellationToken);

            var retryNextKey = false;
            try
            {
                while (true)
                {
                    LlmStreamChunk? chunk = null;
                    try
                    {
                        if (!await enumerator.MoveNextAsync()) break;
                        chunk = enumerator.Current;
                    }
                    catch (LlmTransientProviderException ex) when (!yieldedAnyChunk)
                    {
                        lastError = ex;
                        if (candidate.KeyEntity is not null)
                        {
                            candidate.KeyEntity.RecordFailure(ex.Message, ex.ShouldCooldown ? TimeSpan.FromSeconds(60) : null);
                            await aiRepository.SaveChangesAsync(cancellationToken);
                        }

                        logger.LogWarning(ex, "AI key failover triggered for provider {Provider} model {Model}.", request.Model.Provider, request.Model.ModelId);
                        retryNextKey = true;
                        break;
                    }

                    if (chunk is not null)
                    {
                        yieldedAnyChunk = true;
                        totalTokens = Math.Max(totalTokens, chunk.PromptTokens + chunk.CompletionTokens);
                        yield return chunk with { UsedApiKeyId = candidate.KeyEntity?.Id };
                    }
                }
            }
            finally
            {
                await enumerator.DisposeAsync();
            }

            if (!retryNextKey)
            {
                stopwatch.Stop();
                if (candidate.KeyEntity is not null)
                {
                    candidate.KeyEntity.RecordSuccess((int)stopwatch.ElapsedMilliseconds, totalTokens);
                    await aiRepository.SaveChangesAsync(cancellationToken);
                }

                yield break;
            }
        }

        throw lastError ?? new InvalidOperationException($"Tất cả API Key của {request.Model.Provider} hiện không phản hồi. Vui lòng thử lại sau hoặc chuyển model khác.");
    }

    public async Task<AdminAiApiKeyTestResponse> TestKeyAsync(
        AiApiKey keyEntity,
        string rawApiKey,
        string? preferredModelId,
        CancellationToken cancellationToken)
    {
        var sw = Stopwatch.StartNew();
        var modelId = string.IsNullOrWhiteSpace(preferredModelId)
            ? DefaultProbeModel(keyEntity.Provider)
            : preferredModelId.Trim();

        try
        {
            var client = httpClientFactory.CreateClient(HttpClientName);
            client.Timeout = TimeSpan.FromSeconds(20);

            if (keyEntity.Provider == AiProviderKind.GEMINI)
            {
                var baseUrl = string.IsNullOrWhiteSpace(keyEntity.BaseUrl)
                    ? "https://generativelanguage.googleapis.com"
                    : keyEntity.BaseUrl;
                using var req = new HttpRequestMessage(HttpMethod.Get, $"{baseUrl}/v1beta/models?pageSize=5&key={Uri.EscapeDataString(rawApiKey)}");
                using var res = await client.SendAsync(req, cancellationToken);
                sw.Stop();
                if (!res.IsSuccessStatusCode)
                {
                    var body = await res.Content.ReadAsStringAsync(cancellationToken);
                    return new AdminAiApiKeyTestResponse(false, (int)sw.ElapsedMilliseconds, keyEntity.Provider.ToString(), modelId, $"HTTP {(int)res.StatusCode}: {Truncate(body, 220)}");
                }

                return new AdminAiApiKeyTestResponse(true, (int)sw.ElapsedMilliseconds, keyEntity.Provider.ToString(), modelId, "Kết nối Google Gemini thành công!");
            }

            if (keyEntity.Provider == AiProviderKind.ANTHROPIC)
            {
                var baseUrl = string.IsNullOrWhiteSpace(keyEntity.BaseUrl)
                    ? "https://api.anthropic.com"
                    : keyEntity.BaseUrl;
                using var req = new HttpRequestMessage(HttpMethod.Get, $"{baseUrl}/v1/models");
                req.Headers.Add("x-api-key", rawApiKey);
                req.Headers.Add("anthropic-version", "2023-06-01");
                using var res = await client.SendAsync(req, cancellationToken);
                sw.Stop();
                if (!res.IsSuccessStatusCode)
                {
                    var body = await res.Content.ReadAsStringAsync(cancellationToken);
                    return new AdminAiApiKeyTestResponse(false, (int)sw.ElapsedMilliseconds, keyEntity.Provider.ToString(), modelId, $"HTTP {(int)res.StatusCode}: {Truncate(body, 220)}");
                }

                return new AdminAiApiKeyTestResponse(true, (int)sw.ElapsedMilliseconds, keyEntity.Provider.ToString(), modelId, "Kết nối Anthropic Claude thành công!");
            }

            // OpenAI-compatible (OpenAI, Groq, OpenRouter, DeepSeek, Ollama/Custom)
            var openAiBase = ResolveOpenAiCompatibleBaseUrl(keyEntity.Provider, keyEntity.BaseUrl);
            using var oaiReq = new HttpRequestMessage(HttpMethod.Get, $"{openAiBase}/models");
            if (!string.IsNullOrWhiteSpace(rawApiKey) && !string.Equals(rawApiKey, "ollama", StringComparison.OrdinalIgnoreCase))
            {
                oaiReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", rawApiKey);
            }

            using var oaiRes = await client.SendAsync(oaiReq, cancellationToken);
            sw.Stop();
            if (!oaiRes.IsSuccessStatusCode)
            {
                var body = await oaiRes.Content.ReadAsStringAsync(cancellationToken);
                return new AdminAiApiKeyTestResponse(false, (int)sw.ElapsedMilliseconds, keyEntity.Provider.ToString(), modelId, $"HTTP {(int)oaiRes.StatusCode}: {Truncate(body, 220)}");
            }

            return new AdminAiApiKeyTestResponse(true, (int)sw.ElapsedMilliseconds, keyEntity.Provider.ToString(), modelId, $"Kết nối {keyEntity.Provider} thành công!");
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new AdminAiApiKeyTestResponse(false, (int)sw.ElapsedMilliseconds, keyEntity.Provider.ToString(), modelId, Truncate(ex.Message, 240));
        }
    }

    public async Task<IReadOnlyCollection<DiscoveredProviderModelResponse>> DiscoverProviderModelsAsync(
        AiApiKey keyEntity,
        string rawApiKey,
        IReadOnlySet<string> existingModelIds,
        CancellationToken cancellationToken)
    {
        var client = httpClientFactory.CreateClient(HttpClientName);
        client.Timeout = TimeSpan.FromSeconds(20);
        var results = new List<DiscoveredProviderModelResponse>();

        if (keyEntity.Provider == AiProviderKind.GEMINI)
        {
            var baseUrl = string.IsNullOrWhiteSpace(keyEntity.BaseUrl) ? "https://generativelanguage.googleapis.com" : keyEntity.BaseUrl;
            using var res = await client.GetAsync($"{baseUrl}/v1beta/models?pageSize=60&key={Uri.EscapeDataString(rawApiKey)}", cancellationToken);
            res.EnsureSuccessStatusCode();
            using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync(cancellationToken));
            if (doc.RootElement.TryGetProperty("models", out var modelsArr) && modelsArr.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in modelsArr.EnumerateArray())
                {
                    var name = item.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
                    var modelId = name.StartsWith("models/", StringComparison.OrdinalIgnoreCase) ? name["models/".Length..] : name;
                    if (string.IsNullOrWhiteSpace(modelId)) continue;
                    var supportsGen = item.TryGetProperty("supportedGenerationMethods", out var methods)
                        && methods.ValueKind == JsonValueKind.Array
                        && methods.EnumerateArray().Any(m => m.GetString() == "generateContent");
                    if (!supportsGen) continue;

                    var displayName = item.TryGetProperty("displayName", out var d) ? d.GetString() ?? modelId : modelId;
                    var desc = item.TryGetProperty("description", out var ds) ? ds.GetString() : null;
                    results.Add(new DiscoveredProviderModelResponse(modelId, displayName, Truncate(desc, 180), existingModelIds.Contains(modelId)));
                }
            }

            return results;
        }

        if (keyEntity.Provider == AiProviderKind.ANTHROPIC)
        {
            var baseUrl = string.IsNullOrWhiteSpace(keyEntity.BaseUrl) ? "https://api.anthropic.com" : keyEntity.BaseUrl;
            using var req = new HttpRequestMessage(HttpMethod.Get, $"{baseUrl}/v1/models");
            req.Headers.Add("x-api-key", rawApiKey);
            req.Headers.Add("anthropic-version", "2023-06-01");
            using var res = await client.SendAsync(req, cancellationToken);
            res.EnsureSuccessStatusCode();
            using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync(cancellationToken));
            if (doc.RootElement.TryGetProperty("data", out var dataArr) && dataArr.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in dataArr.EnumerateArray())
                {
                    var id = item.TryGetProperty("id", out var idProp) ? idProp.GetString() ?? "" : "";
                    if (string.IsNullOrWhiteSpace(id)) continue;
                    var display = item.TryGetProperty("display_name", out var disp) ? disp.GetString() ?? id : id;
                    results.Add(new DiscoveredProviderModelResponse(id, display, null, existingModelIds.Contains(id)));
                }
            }

            return results;
        }

        var openAiBase = ResolveOpenAiCompatibleBaseUrl(keyEntity.Provider, keyEntity.BaseUrl);
        using var oaiReq = new HttpRequestMessage(HttpMethod.Get, $"{openAiBase}/models");
        if (!string.IsNullOrWhiteSpace(rawApiKey) && !string.Equals(rawApiKey, "ollama", StringComparison.OrdinalIgnoreCase))
        {
            oaiReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", rawApiKey);
        }

        using var oaiRes = await client.SendAsync(oaiReq, cancellationToken);
        if (!oaiRes.IsSuccessStatusCode)
        {
            var err = await oaiRes.Content.ReadAsStringAsync(cancellationToken);
            throw new InvalidOperationException($"Không thể tải danh sách model từ {keyEntity.Provider} (HTTP {(int)oaiRes.StatusCode}): {Truncate(err, 220)}");
        }
        using var oaiDoc = JsonDocument.Parse(await oaiRes.Content.ReadAsStringAsync(cancellationToken));
        if (oaiDoc.RootElement.TryGetProperty("data", out var oaiArr) && oaiArr.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in oaiArr.EnumerateArray().Take(80))
            {
                var id = item.TryGetProperty("id", out var idProp) ? idProp.GetString() ?? "" : "";
                if (string.IsNullOrWhiteSpace(id)) continue;
                var name = item.TryGetProperty("name", out var nameProp) ? nameProp.GetString() ?? id : id;
                results.Add(new DiscoveredProviderModelResponse(id, name, null, existingModelIds.Contains(id)));
            }
        }

        return results;
    }

    public async Task<string?> TranscribeAudioAsync(
        byte[] audioBytes,
        string mimeType,
        string language,
        CancellationToken cancellationToken)
    {
        if (audioBytes.Length == 0) return string.Empty;

        var client = httpClientFactory.CreateClient(HttpClientName);
        client.Timeout = TimeSpan.FromSeconds(30);
        var normalizedLang = string.IsNullOrWhiteSpace(language) ? "vi" : language.Trim();

        // 1. Ưu tiên Gemini multimodal inlineData (hỗ trợ tốt tiếng Việt & nhiều định dạng audio)
        var geminiKeys = await ResolveCandidateKeysAsync(AiProviderKind.GEMINI, cancellationToken);
        if (geminiKeys.Count > 0)
        {
            var base64Audio = Convert.ToBase64String(audioBytes);
            var prompt = normalizedLang.StartsWith("vi", StringComparison.OrdinalIgnoreCase)
                ? "Hãy chép lại chính xác lời nói tiếng Việt trong đoạn âm thanh này. Chỉ trả về đúng phần văn bản đã nói, không thêm bình luận hay dấu ngoặc."
                : $"Transcribe the spoken audio accurately in language '{normalizedLang}'. Return only the verbatim transcript without commentary.";

            foreach (var candidate in geminiKeys)
            {
                try
                {
                    var baseUrl = string.IsNullOrWhiteSpace(candidate.BaseUrl)
                        ? "https://generativelanguage.googleapis.com"
                        : candidate.BaseUrl.TrimEnd('/');
                    var url = $"{baseUrl}/v1beta/models/gemini-2.5-flash:generateContent?key={Uri.EscapeDataString(candidate.RawKey)}";
                    var body = new
                    {
                        contents = new[]
                        {
                            new
                            {
                                role = "user",
                                parts = new object[]
                                {
                                    new { inlineData = new { mimeType, data = base64Audio } },
                                    new { text = prompt }
                                }
                            }
                        },
                        generationConfig = new { temperature = 0.0, maxOutputTokens = 512 }
                    };

                    using var req = new HttpRequestMessage(HttpMethod.Post, url)
                    {
                        Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json")
                    };
                    using var res = await client.SendAsync(req, cancellationToken);
                    if (!res.IsSuccessStatusCode)
                    {
                        logger.LogWarning("Gemini audio transcription failed with HTTP {Status}.", (int)res.StatusCode);
                        continue;
                    }

                    using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync(cancellationToken));
                    if (doc.RootElement.TryGetProperty("candidates", out var candidatesProp) &&
                        candidatesProp.ValueKind == JsonValueKind.Array &&
                        candidatesProp.GetArrayLength() > 0 &&
                        candidatesProp[0].TryGetProperty("content", out var contentProp) &&
                        contentProp.TryGetProperty("parts", out var partsProp) &&
                        partsProp.ValueKind == JsonValueKind.Array)
                    {
                        var sb = new StringBuilder();
                        foreach (var part in partsProp.EnumerateArray())
                        {
                            if (part.TryGetProperty("text", out var textProp) && textProp.ValueKind == JsonValueKind.String)
                            {
                                sb.Append(textProp.GetString());
                            }
                        }

                        var transcript = sb.ToString().Trim();
                        if (!string.IsNullOrWhiteSpace(transcript))
                        {
                            return transcript;
                        }
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogWarning(ex, "Gemini audio transcription threw an exception.");
                }
            }
        }

        // 2. Fallback sang OpenAI / Groq Whisper API
        var ext = mimeType.ToLowerInvariant() switch
        {
            "audio/mpeg" or "audio/mp3" => ".mp3",
            "audio/wav" => ".wav",
            "audio/webm" => ".webm",
            "audio/ogg" => ".ogg",
            "audio/aac" => ".aac",
            _ => ".m4a"
        };

        foreach (var (provider, modelId) in new[]
        {
            (AiProviderKind.GROQ, "whisper-large-v3-turbo"),
            (AiProviderKind.OPENAI, "whisper-1")
        })
        {
            var keys = await ResolveCandidateKeysAsync(provider, cancellationToken);
            foreach (var candidate in keys)
            {
                try
                {
                    var openAiBase = ResolveOpenAiCompatibleBaseUrl(provider, candidate.BaseUrl);
                    using var form = new MultipartFormDataContent();
                    var audioContent = new ByteArrayContent(audioBytes);
                    audioContent.Headers.ContentType = new MediaTypeHeaderValue(mimeType);
                    form.Add(audioContent, "file", $"voice{ext}");
                    form.Add(new StringContent(modelId), "model");
                    form.Add(new StringContent(normalizedLang.Split('-')[0]), "language");

                    using var req = new HttpRequestMessage(HttpMethod.Post, $"{openAiBase}/audio/transcriptions")
                    {
                        Content = form
                    };
                    req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", candidate.RawKey);

                    using var res = await client.SendAsync(req, cancellationToken);
                    if (!res.IsSuccessStatusCode)
                    {
                        logger.LogWarning("{Provider} audio transcription failed with HTTP {Status}.", provider, (int)res.StatusCode);
                        continue;
                    }

                    using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync(cancellationToken));
                    if (doc.RootElement.TryGetProperty("text", out var textProp) && textProp.ValueKind == JsonValueKind.String)
                    {
                        var transcript = textProp.GetString()?.Trim();
                        if (!string.IsNullOrWhiteSpace(transcript))
                        {
                            return transcript;
                        }
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogWarning(ex, "{Provider} audio transcription threw an exception.", provider);
                }
            }
        }

        return geminiKeys.Count > 0 ? string.Empty : null;
    }

    // ---------- Candidate Key Pool Resolution ----------

    private async Task<List<KeyCandidate>> ResolveCandidateKeysAsync(AiProviderKind provider, CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.UtcNow;
        var dbKeys = (await aiRepository.ListApiKeysAsync(activeOnly: true, cancellationToken))
            .Where(k => k.Provider == provider && (k.CooldownUntil is null || k.CooldownUntil <= now))
            .OrderBy(k => k.Priority)
            .ThenBy(k => k.CreatedAt)
            .ToList();

        var candidates = new List<KeyCandidate>();
        foreach (var k in dbKeys)
        {
            var decrypted = secretProtector.Decrypt(k.EncryptedKey);
            if (!string.IsNullOrWhiteSpace(decrypted))
            {
                candidates.Add(new KeyCandidate(k, decrypted, k.BaseUrl));
            }
        }

        var envFallback = ResolveEnvFallbackKey(provider);
        var hasExplicitOllamaConfig = provider == AiProviderKind.OLLAMA_CUSTOM
            && (!string.IsNullOrWhiteSpace(configuration["Ai:Keys:Ollama"])
                || !string.IsNullOrWhiteSpace(configuration["Ai:BaseUrls:Ollama"]));
        var allowImplicitOllama = provider == AiProviderKind.OLLAMA_CUSTOM && hasExplicitOllamaConfig;
        if (!string.IsNullOrWhiteSpace(envFallback) && (provider != AiProviderKind.OLLAMA_CUSTOM || allowImplicitOllama))
        {
            candidates.Add(new KeyCandidate(null, envFallback, ResolveEnvFallbackBaseUrl(provider)));
        }

        return candidates;
    }

    private string? ResolveEnvFallbackKey(AiProviderKind provider) => provider switch
    {
        AiProviderKind.GEMINI => FirstNonEmpty(configuration["Ai:Keys:Gemini"], configuration["Gemini:ApiKey"], configuration["GEMINI_API_KEY"]),
        AiProviderKind.OPENAI => FirstNonEmpty(configuration["Ai:Keys:OpenAi"], configuration["OpenAi:ApiKey"], configuration["OPENAI_API_KEY"]),
        AiProviderKind.ANTHROPIC => FirstNonEmpty(configuration["Ai:Keys:Anthropic"], configuration["Anthropic:ApiKey"], configuration["ANTHROPIC_API_KEY"]),
        AiProviderKind.GROQ => FirstNonEmpty(configuration["Ai:Keys:Groq"], configuration["Groq:ApiKey"], configuration["GROQ_API_KEY"]),
        AiProviderKind.OPENROUTER => FirstNonEmpty(configuration["Ai:Keys:OpenRouter"], configuration["OpenRouter:ApiKey"], configuration["OPENROUTER_API_KEY"]),
        AiProviderKind.DEEPSEEK => FirstNonEmpty(configuration["Ai:Keys:DeepSeek"], configuration["DeepSeek:ApiKey"], configuration["DEEPSEEK_API_KEY"]),
        AiProviderKind.OLLAMA_CUSTOM => FirstNonEmpty(configuration["Ai:Keys:Ollama"], "ollama"),
        _ => null,
    };

    private string? ResolveEnvFallbackBaseUrl(AiProviderKind provider) => provider switch
    {
        AiProviderKind.OLLAMA_CUSTOM => FirstNonEmpty(configuration["Ai:BaseUrls:Ollama"], "http://localhost:11434/v1"),
        _ => null,
    };

    private static string? FirstNonEmpty(params string?[] values) =>
        values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v))?.Trim();

    // ---------- Dispatch Streaming by Protocol ----------

    private IAsyncEnumerable<LlmStreamChunk> StreamWithCandidateAsync(
        LlmCompletionRequest request,
        KeyCandidate candidate,
        CancellationToken cancellationToken) =>
        request.Model.Provider switch
        {
            AiProviderKind.GEMINI => StreamGeminiAsync(request, candidate, cancellationToken),
            AiProviderKind.ANTHROPIC => StreamAnthropicAsync(request, candidate, cancellationToken),
            _ => StreamOpenAiCompatibleAsync(request, candidate, cancellationToken),
        };

    // ---------- Protocol 1: Google Gemini SSE ----------

    private async IAsyncEnumerable<LlmStreamChunk> StreamGeminiAsync(
        LlmCompletionRequest request,
        KeyCandidate candidate,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var baseUrl = string.IsNullOrWhiteSpace(candidate.BaseUrl)
            ? "https://generativelanguage.googleapis.com"
            : candidate.BaseUrl.TrimEnd('/');
        var url = $"{baseUrl}/v1beta/models/{Uri.EscapeDataString(request.Model.ModelId)}:streamGenerateContent?alt=sse&key={Uri.EscapeDataString(candidate.RawKey)}";

        var contents = new List<object>();
        foreach (var turn in request.Messages)
        {
            if (string.Equals(turn.Role, "user", StringComparison.OrdinalIgnoreCase))
            {
                var parts = new List<object>();
                if (turn.Attachments is { Count: > 0 })
                {
                    foreach (var att in turn.Attachments)
                    {
                        parts.Add(new { inlineData = new { mimeType = att.MimeType, data = att.Base64Data } });
                    }
                }
                parts.Add(new { text = string.IsNullOrWhiteSpace(turn.Content) ? "Hãy xem và phân tích hình ảnh đính kèm." : turn.Content });
                contents.Add(new { role = "user", parts });
            }
            else if (string.Equals(turn.Role, "assistant", StringComparison.OrdinalIgnoreCase))
            {
                var parts = new List<object>();
                if (!string.IsNullOrEmpty(turn.Content)) parts.Add(new { text = turn.Content });
                if (turn.ToolCalls is not null)
                {
                    foreach (var tc in turn.ToolCalls)
                    {
                        var partObj = new Dictionary<string, object?>
                        {
                            ["functionCall"] = new { name = tc.Name, args = tc.Arguments },
                        };
                        if (!string.IsNullOrWhiteSpace(tc.ThoughtSignature))
                        {
                            partObj["thoughtSignature"] = tc.ThoughtSignature;
                        }
                        parts.Add(partObj);
                    }
                }
                if (parts.Count > 0) contents.Add(new { role = "model", parts });
            }
            else if (string.Equals(turn.Role, "tool", StringComparison.OrdinalIgnoreCase))
            {
                JsonElement responseJson;
                try { responseJson = JsonSerializer.Deserialize<JsonElement>(turn.Content); }
                catch (JsonException) { responseJson = JsonSerializer.SerializeToElement(new { result = turn.Content }); }

                var responsePart = new
                {
                    functionResponse = new
                    {
                        name = turn.ToolName ?? "tool",
                        response = responseJson,
                    },
                };
                // Gemini prefers grouping consecutive tool responses into one user turn
                if (contents.Count > 0 && contents[^1] is GeminiToolTurn existingTurn)
                {
                    existingTurn.parts.Add(responsePart);
                }
                else
                {
                    contents.Add(new GeminiToolTurn("user", [responsePart]));
                }
            }
        }

        var payload = new Dictionary<string, object?>
        {
            ["systemInstruction"] = new { parts = new[] { new { text = request.SystemInstruction } } },
            ["contents"] = contents,
            ["generationConfig"] = new
            {
                temperature = request.Temperature,
                maxOutputTokens = request.MaxOutputTokens,
            },
        };

        if (request.Model.SupportsToolCalling && request.Tools.Count > 0)
        {
            payload["tools"] = new[]
            {
                new
                {
                    functionDeclarations = request.Tools.Select(t => new
                    {
                        name = t.Name,
                        description = t.Description,
                        parameters = SanitizeSchemaForGemini(t.ParameterSchema),
                    }).ToArray(),
                },
            };
        }

        var client = httpClientFactory.CreateClient(HttpClientName);
        client.Timeout = TimeSpan.FromMinutes(2);
        using var httpRequest = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json"),
        };

        using var response = await client.SendAsync(httpRequest, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        await EnsureSuccessOrThrowTransientAsync(response, cancellationToken);

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var reader = new StreamReader(stream);

        var collectedToolCalls = new List<LlmToolCallRequest>();
        var promptTokens = 0;
        var completionTokens = 0;

        while (await reader.ReadLineAsync(cancellationToken) is { } line)
        {
            if (!line.StartsWith("data:", StringComparison.Ordinal)) continue;

            var json = line["data:".Length..].Trim();
            if (string.IsNullOrWhiteSpace(json) || json == "[DONE]") continue;

            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            if (root.TryGetProperty("usageMetadata", out var usage))
            {
                if (usage.TryGetProperty("promptTokenCount", out var pt)) promptTokens = pt.GetInt32();
                if (usage.TryGetProperty("candidatesTokenCount", out var ct)) completionTokens = ct.GetInt32();
            }

            if (root.TryGetProperty("candidates", out var candidates) && candidates.ValueKind == JsonValueKind.Array && candidates.GetArrayLength() > 0)
            {
                var first = candidates[0];
                if (first.TryGetProperty("content", out var content) && content.TryGetProperty("parts", out var parts) && parts.ValueKind == JsonValueKind.Array)
                {
                    foreach (var part in parts.EnumerateArray())
                    {
                        if (part.TryGetProperty("text", out var textProp))
                        {
                            var delta = textProp.GetString();
                            if (!string.IsNullOrEmpty(delta))
                            {
                                yield return new LlmStreamChunk(TextDelta: delta, PromptTokens: promptTokens, CompletionTokens: completionTokens);
                            }
                        }

                        if (part.TryGetProperty("functionCall", out var fc))
                        {
                            var fnName = fc.TryGetProperty("name", out var nProp) ? nProp.GetString() ?? "" : "";
                            var fnArgs = fc.TryGetProperty("args", out var aProp) ? aProp.Clone() : JsonSerializer.SerializeToElement(new { });
                            var sig = part.TryGetProperty("thoughtSignature", out var tsProp) ? tsProp.GetString() : null;
                            if (!string.IsNullOrWhiteSpace(fnName))
                            {
                                collectedToolCalls.Add(new LlmToolCallRequest(Guid.NewGuid().ToString("N"), fnName, fnArgs, sig));
                            }
                        }
                    }
                }
            }
        }

        yield return new LlmStreamChunk(
            ToolCalls: collectedToolCalls.Count > 0 ? collectedToolCalls : null,
            PromptTokens: promptTokens,
            CompletionTokens: completionTokens,
            IsCompleted: true);
    }

    // ---------- Protocol 2: Anthropic Claude SSE ----------

    private async IAsyncEnumerable<LlmStreamChunk> StreamAnthropicAsync(
        LlmCompletionRequest request,
        KeyCandidate candidate,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var baseUrl = string.IsNullOrWhiteSpace(candidate.BaseUrl) ? "https://api.anthropic.com" : candidate.BaseUrl.TrimEnd('/');
        var messages = new List<object>();

        foreach (var turn in request.Messages)
        {
            if (string.Equals(turn.Role, "user", StringComparison.OrdinalIgnoreCase))
            {
                if (turn.Attachments is { Count: > 0 })
                {
                    var blocks = new List<object>();
                    foreach (var att in turn.Attachments)
                    {
                        var isPdf = string.Equals(att.MimeType, "application/pdf", StringComparison.OrdinalIgnoreCase);
                        blocks.Add(new
                        {
                            type = isPdf ? "document" : "image",
                            source = new
                            {
                                type = "base64",
                                media_type = att.MimeType,
                                data = att.Base64Data,
                            },
                        });
                    }
                    blocks.Add(new { type = "text", text = string.IsNullOrWhiteSpace(turn.Content) ? "Hãy xem và phân tích hình ảnh đính kèm." : turn.Content });
                    messages.Add(new { role = "user", content = blocks });
                }
                else
                {
                    messages.Add(new { role = "user", content = turn.Content });
                }
            }
            else if (string.Equals(turn.Role, "assistant", StringComparison.OrdinalIgnoreCase))
            {
                var blocks = new List<object>();
                if (!string.IsNullOrEmpty(turn.Content)) blocks.Add(new { type = "text", text = turn.Content });
                if (turn.ToolCalls is not null)
                {
                    foreach (var tc in turn.ToolCalls)
                    {
                        blocks.Add(new { type = "tool_use", id = tc.CallId, name = tc.Name, input = tc.Arguments });
                    }
                }
                if (blocks.Count > 0) messages.Add(new { role = "assistant", content = blocks });
            }
            else if (string.Equals(turn.Role, "tool", StringComparison.OrdinalIgnoreCase))
            {
                var resultBlock = new
                {
                    type = "tool_result",
                    tool_use_id = turn.ToolCallId ?? "tool_call",
                    content = turn.Content,
                };
                if (messages.Count > 0 && messages[^1] is AnthropicToolTurn existingUserToolTurn)
                {
                    existingUserToolTurn.content.Add(resultBlock);
                }
                else
                {
                    messages.Add(new AnthropicToolTurn("user", [resultBlock]));
                }
            }
        }

        var payload = new Dictionary<string, object?>
        {
            ["model"] = request.Model.ModelId,
            ["system"] = request.SystemInstruction,
            ["messages"] = messages,
            ["max_tokens"] = request.MaxOutputTokens,
            ["temperature"] = request.Temperature,
            ["stream"] = true,
        };

        if (request.Model.SupportsToolCalling && request.Tools.Count > 0)
        {
            payload["tools"] = request.Tools.Select(t => new
            {
                name = t.Name,
                description = t.Description,
                input_schema = t.ParameterSchema,
            }).ToArray();
        }

        var client = httpClientFactory.CreateClient(HttpClientName);
        client.Timeout = TimeSpan.FromMinutes(2);
        using var httpRequest = new HttpRequestMessage(HttpMethod.Post, $"{baseUrl}/v1/messages")
        {
            Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json"),
        };
        httpRequest.Headers.Add("x-api-key", candidate.RawKey);
        httpRequest.Headers.Add("anthropic-version", "2023-06-01");

        using var response = await client.SendAsync(httpRequest, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        await EnsureSuccessOrThrowTransientAsync(response, cancellationToken);

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var reader = new StreamReader(stream);

        var activeToolBuilders = new Dictionary<int, (string Id, string Name, StringBuilder JsonArgs)>();
        var completedToolCalls = new List<LlmToolCallRequest>();
        var promptTokens = 0;
        var completionTokens = 0;

        while (await reader.ReadLineAsync(cancellationToken) is { } line)
        {
            if (!line.StartsWith("data:", StringComparison.Ordinal)) continue;

            var json = line["data:".Length..].Trim();
            if (string.IsNullOrWhiteSpace(json) || json == "[DONE]") continue;

            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var eventType = root.TryGetProperty("type", out var tProp) ? tProp.GetString() : null;

            if (eventType == "message_start" && root.TryGetProperty("message", out var msg) && msg.TryGetProperty("usage", out var uStart))
            {
                if (uStart.TryGetProperty("input_tokens", out var it)) promptTokens = it.GetInt32();
            }
            else if (eventType == "message_delta" && root.TryGetProperty("usage", out var uDelta))
            {
                if (uDelta.TryGetProperty("output_tokens", out var ot)) completionTokens = ot.GetInt32();
            }
            else if (eventType == "content_block_start" && root.TryGetProperty("content_block", out var block))
            {
                var idx = root.TryGetProperty("index", out var iProp) ? iProp.GetInt32() : 0;
                var bType = block.TryGetProperty("type", out var bt) ? bt.GetString() : null;
                if (bType == "tool_use")
                {
                    var id = block.TryGetProperty("id", out var idP) ? idP.GetString() ?? Guid.NewGuid().ToString("N") : Guid.NewGuid().ToString("N");
                    var name = block.TryGetProperty("name", out var nP) ? nP.GetString() ?? "" : "";
                    activeToolBuilders[idx] = (id, name, new StringBuilder());
                }
            }
            else if (eventType == "content_block_delta" && root.TryGetProperty("delta", out var delta))
            {
                var idx = root.TryGetProperty("index", out var iProp) ? iProp.GetInt32() : 0;
                var dType = delta.TryGetProperty("type", out var dt) ? dt.GetString() : null;
                if (dType == "text_delta" && delta.TryGetProperty("text", out var txt))
                {
                    var str = txt.GetString();
                    if (!string.IsNullOrEmpty(str))
                    {
                        yield return new LlmStreamChunk(TextDelta: str, PromptTokens: promptTokens, CompletionTokens: completionTokens);
                    }
                }
                else if (dType == "input_json_delta" && delta.TryGetProperty("partial_json", out var pj) && activeToolBuilders.TryGetValue(idx, out var builder))
                {
                    builder.JsonArgs.Append(pj.GetString());
                }
            }
            else if (eventType == "content_block_stop")
            {
                var idx = root.TryGetProperty("index", out var iProp) ? iProp.GetInt32() : 0;
                if (activeToolBuilders.Remove(idx, out var done))
                {
                    var argsElement = ParseSafeJson(done.JsonArgs.ToString());
                    completedToolCalls.Add(new LlmToolCallRequest(done.Id, done.Name, argsElement));
                }
            }
        }

        yield return new LlmStreamChunk(
            ToolCalls: completedToolCalls.Count > 0 ? completedToolCalls : null,
            PromptTokens: promptTokens,
            CompletionTokens: completionTokens,
            IsCompleted: true);
    }

    // ---------- Protocol 3: OpenAI & Universal Compatible SSE ----------

    private async IAsyncEnumerable<LlmStreamChunk> StreamOpenAiCompatibleAsync(
        LlmCompletionRequest request,
        KeyCandidate candidate,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var baseUrl = ResolveOpenAiCompatibleBaseUrl(request.Model.Provider, candidate.BaseUrl);
        var messages = new List<object>
        {
            new { role = "system", content = request.SystemInstruction },
        };

        foreach (var turn in request.Messages)
        {
            if (string.Equals(turn.Role, "user", StringComparison.OrdinalIgnoreCase))
            {
                if (turn.Attachments is { Count: > 0 })
                {
                    var parts = new List<object>
                    {
                        new { type = "text", text = string.IsNullOrWhiteSpace(turn.Content) ? "Hãy xem và phân tích hình ảnh đính kèm." : turn.Content },
                    };
                    foreach (var att in turn.Attachments)
                    {
                        if (att.MimeType.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
                        {
                            parts.Add(new
                            {
                                type = "image_url",
                                image_url = new { url = $"data:{att.MimeType};base64,{att.Base64Data}" },
                            });
                        }
                        else
                        {
                            parts.Add(new
                            {
                                type = "text",
                                text = $"[Tài liệu đính kèm ({att.MimeType}): {att.FileName ?? "attachment"}]",
                            });
                        }
                    }
                    messages.Add(new { role = "user", content = parts });
                }
                else
                {
                    messages.Add(new { role = "user", content = turn.Content });
                }
            }
            else if (string.Equals(turn.Role, "assistant", StringComparison.OrdinalIgnoreCase))
            {
                if (turn.ToolCalls is { Count: > 0 })
                {
                    messages.Add(new
                    {
                        role = "assistant",
                        content = string.IsNullOrEmpty(turn.Content) ? null : turn.Content,
                        tool_calls = turn.ToolCalls.Select(tc => new
                        {
                            id = tc.CallId,
                            type = "function",
                            function = new
                            {
                                name = tc.Name,
                                arguments = tc.Arguments.GetRawText(),
                            },
                        }).ToArray(),
                    });
                }
                else
                {
                    messages.Add(new { role = "assistant", content = turn.Content });
                }
            }
            else if (string.Equals(turn.Role, "tool", StringComparison.OrdinalIgnoreCase))
            {
                messages.Add(new
                {
                    role = "tool",
                    tool_call_id = turn.ToolCallId ?? "call_0",
                    content = turn.Content,
                });
            }
        }

        var payload = new Dictionary<string, object?>
        {
            ["model"] = request.Model.ModelId,
            ["messages"] = messages,
            ["stream"] = true,
            ["max_tokens"] = request.MaxOutputTokens,
        };

        if (request.Model.Provider is AiProviderKind.OPENAI or AiProviderKind.GROQ or AiProviderKind.OPENROUTER or AiProviderKind.DEEPSEEK)
        {
            payload["stream_options"] = new { include_usage = true };
        }

        // DeepSeek-R1 & reasoning models reject temperature sometimes; pass when standard
        if (!request.Model.ModelId.Contains("reasoner", StringComparison.OrdinalIgnoreCase) && !request.Model.ModelId.StartsWith("o", StringComparison.OrdinalIgnoreCase))
        {
            payload["temperature"] = request.Temperature;
        }

        if (request.Model.SupportsToolCalling && request.Tools.Count > 0)
        {
            payload["tools"] = request.Tools.Select(t => new
            {
                type = "function",
                function = new
                {
                    name = t.Name,
                    description = t.Description,
                    parameters = t.ParameterSchema,
                },
            }).ToArray();
            payload["tool_choice"] = "auto";
        }

        var client = httpClientFactory.CreateClient(HttpClientName);
        client.Timeout = TimeSpan.FromMinutes(2);
        using var httpRequest = new HttpRequestMessage(HttpMethod.Post, $"{baseUrl}/chat/completions")
        {
            Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json"),
        };

        if (!string.IsNullOrWhiteSpace(candidate.RawKey) && !string.Equals(candidate.RawKey, "ollama", StringComparison.OrdinalIgnoreCase))
        {
            httpRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", candidate.RawKey);
        }

        if (request.Model.Provider == AiProviderKind.OPENROUTER)
        {
            httpRequest.Headers.TryAddWithoutValidation("HTTP-Referer", "https://skillbridge.dntu.edu.vn");
            httpRequest.Headers.TryAddWithoutValidation("X-Title", "DNTU SkillBridge AI Copilot");
        }

        using var response = await client.SendAsync(httpRequest, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        await EnsureSuccessOrThrowTransientAsync(response, cancellationToken);

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var reader = new StreamReader(stream);

        var toolAccumulators = new Dictionary<int, (string Id, string Name, StringBuilder Args)>();
        var promptTokens = 0;
        var completionTokens = 0;

        while (await reader.ReadLineAsync(cancellationToken) is { } line)
        {
            if (!line.StartsWith("data:", StringComparison.Ordinal)) continue;

            var json = line["data:".Length..].Trim();
            if (string.IsNullOrWhiteSpace(json) || json == "[DONE]") continue;

            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            if (root.TryGetProperty("usage", out var usage) && usage.ValueKind == JsonValueKind.Object)
            {
                if (usage.TryGetProperty("prompt_tokens", out var pt)) promptTokens = pt.GetInt32();
                if (usage.TryGetProperty("completion_tokens", out var ct)) completionTokens = ct.GetInt32();
            }

            if (!root.TryGetProperty("choices", out var choices) || choices.ValueKind != JsonValueKind.Array || choices.GetArrayLength() == 0)
            {
                continue;
            }

            var choice = choices[0];
            if (!choice.TryGetProperty("delta", out var delta) || delta.ValueKind != JsonValueKind.Object) continue;

            if (delta.TryGetProperty("content", out var contentProp) && contentProp.ValueKind == JsonValueKind.String)
            {
                var text = contentProp.GetString();
                if (!string.IsNullOrEmpty(text))
                {
                    yield return new LlmStreamChunk(TextDelta: text, PromptTokens: promptTokens, CompletionTokens: completionTokens);
                }
            }

            if (delta.TryGetProperty("tool_calls", out var toolCallsArr) && toolCallsArr.ValueKind == JsonValueKind.Array)
            {
                foreach (var tc in toolCallsArr.EnumerateArray())
                {
                    var index = tc.TryGetProperty("index", out var idxProp) ? idxProp.GetInt32() : 0;
                    if (!toolAccumulators.TryGetValue(index, out var entry))
                    {
                        entry = (Guid.NewGuid().ToString("N"), string.Empty, new StringBuilder());
                    }

                    if (tc.TryGetProperty("id", out var idProp) && !string.IsNullOrWhiteSpace(idProp.GetString()))
                    {
                        entry.Id = idProp.GetString()!;
                    }

                    if (tc.TryGetProperty("function", out var fn))
                    {
                        if (fn.TryGetProperty("name", out var nProp) && !string.IsNullOrWhiteSpace(nProp.GetString()))
                        {
                            entry.Name += nProp.GetString();
                        }

                        if (fn.TryGetProperty("arguments", out var aProp) && aProp.ValueKind == JsonValueKind.String)
                        {
                            entry.Args.Append(aProp.GetString());
                        }
                    }

                    toolAccumulators[index] = entry;
                }
            }
        }

        var completedTools = toolAccumulators
            .OrderBy(kv => kv.Key)
            .Where(kv => !string.IsNullOrWhiteSpace(kv.Value.Name))
            .Select(kv => new LlmToolCallRequest(kv.Value.Id, kv.Value.Name, ParseSafeJson(kv.Value.Args.ToString())))
            .ToList();

        yield return new LlmStreamChunk(
            ToolCalls: completedTools.Count > 0 ? completedTools : null,
            PromptTokens: promptTokens,
            CompletionTokens: completionTokens,
            IsCompleted: true);
    }

    // ---------- Helpers ----------

    private static async Task EnsureSuccessOrThrowTransientAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (response.IsSuccessStatusCode) return;

        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        var shouldCooldown = response.StatusCode is HttpStatusCode.TooManyRequests
            or HttpStatusCode.ServiceUnavailable
            or HttpStatusCode.Unauthorized
            or HttpStatusCode.Forbidden
            or HttpStatusCode.PaymentRequired;

        var isFailoverStatus = shouldCooldown || (int)response.StatusCode >= 500;
        var summary = $"Provider HTTP {(int)response.StatusCode}: {Truncate(body, 280)}";
        if (isFailoverStatus)
        {
            throw new LlmTransientProviderException(summary, shouldCooldown);
        }

        throw new InvalidOperationException(summary);
    }

    private static string ResolveOpenAiCompatibleBaseUrl(AiProviderKind provider, string? customBaseUrl)
    {
        if (!string.IsNullOrWhiteSpace(customBaseUrl))
        {
            return customBaseUrl.Trim().TrimEnd('/');
        }

        return provider switch
        {
            AiProviderKind.GROQ => "https://api.groq.com/openai/v1",
            AiProviderKind.OPENROUTER => "https://openrouter.ai/api/v1",
            AiProviderKind.DEEPSEEK => "https://api.deepseek.com/v1",
            AiProviderKind.OLLAMA_CUSTOM => "http://localhost:11434/v1",
            _ => "https://api.openai.com/v1",
        };
    }

    private static string DefaultProbeModel(AiProviderKind provider) => provider switch
    {
        AiProviderKind.GEMINI => "gemini-2.5-flash",
        AiProviderKind.ANTHROPIC => "claude-haiku-4-5",
        AiProviderKind.GROQ => "llama-3.3-70b-versatile",
        AiProviderKind.DEEPSEEK => "deepseek-chat",
        AiProviderKind.OPENROUTER => "google/gemini-2.5-flash",
        _ => "gpt-4.1-mini",
    };

    private static JsonElement ParseSafeJson(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return JsonSerializer.SerializeToElement(new { });
        try { return JsonSerializer.Deserialize<JsonElement>(raw); }
        catch (JsonException) { return JsonSerializer.SerializeToElement(new { raw }); }
    }

    private static string Truncate(string? value, int max)
    {
        if (string.IsNullOrWhiteSpace(value)) return string.Empty;
        var cleaned = value.ReplaceLineEndings(" ").Trim();
        return cleaned.Length <= max ? cleaned : cleaned[..max] + "…";
    }

    private sealed record KeyCandidate(AiApiKey? KeyEntity, string RawKey, string? BaseUrl);
    private sealed record GeminiToolTurn(string role, List<object> parts);
    private sealed record AnthropicToolTurn(string role, List<object> content);

    /// <summary>
    /// Google Gemini REST API chỉ chấp nhận tập con OpenAPI 3.0 trong functionDeclarations.parameters;
    /// cần loại bỏ minimum/maximum/additionalProperties/$schema/minItems/maxItems/default để tránh HTTP 400.
    /// </summary>
    private static JsonElement SanitizeSchemaForGemini(JsonElement element)
    {
        var sanitized = SanitizeSchemaObject(element);
        return JsonSerializer.SerializeToElement(sanitized);
    }

    private static object? SanitizeSchemaObject(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            return element.Clone();
        }

        var dict = new Dictionary<string, object?>();
        foreach (var prop in element.EnumerateObject())
        {
            switch (prop.Name)
            {
                case "description":
                case "format":
                    if (prop.Value.ValueKind == JsonValueKind.String)
                    {
                        dict[prop.Name] = prop.Value.GetString();
                    }
                    break;
                case "nullable":
                    if (prop.Value.ValueKind is JsonValueKind.True or JsonValueKind.False)
                    {
                        dict["nullable"] = prop.Value.GetBoolean();
                    }
                    break;
                case "type":
                    if (prop.Value.ValueKind == JsonValueKind.String)
                    {
                        dict["type"] = prop.Value.GetString()?.ToUpperInvariant() switch
                        {
                            "STRING" => "STRING",
                            "INTEGER" => "INTEGER",
                            "NUMBER" => "NUMBER",
                            "BOOLEAN" => "BOOLEAN",
                            "ARRAY" => "ARRAY",
                            "OBJECT" => "OBJECT",
                            var other => other?.ToLowerInvariant() ?? "STRING",
                        };
                    }
                    else if (prop.Value.ValueKind == JsonValueKind.Array)
                    {
                        var types = prop.Value.EnumerateArray().Select(x => x.GetString()).Where(x => !string.IsNullOrWhiteSpace(x)).ToList();
                        var nonNull = types.FirstOrDefault(t => !string.Equals(t, "null", StringComparison.OrdinalIgnoreCase)) ?? "string";
                        dict["type"] = nonNull.ToUpperInvariant();
                        if (types.Any(t => string.Equals(t, "null", StringComparison.OrdinalIgnoreCase)))
                        {
                            dict["nullable"] = true;
                        }
                    }
                    break;
                case "enum":
                case "required":
                    if (prop.Value.ValueKind == JsonValueKind.Array)
                    {
                        dict[prop.Name] = prop.Value.EnumerateArray().Select(v => v.Clone()).ToList();
                    }
                    break;
                case "items":
                    if (prop.Value.ValueKind == JsonValueKind.Object)
                    {
                        dict["items"] = SanitizeSchemaObject(prop.Value);
                    }
                    break;
                case "properties":
                    if (prop.Value.ValueKind == JsonValueKind.Object)
                    {
                        var inner = new Dictionary<string, object?>();
                        foreach (var sub in prop.Value.EnumerateObject())
                        {
                            inner[sub.Name] = SanitizeSchemaObject(sub.Value);
                        }
                        dict["properties"] = inner;
                    }
                    break;
            }
        }

        return dict;
    }

    private sealed class LlmTransientProviderException(string message, bool shouldCooldown) : Exception(message)
    {
        public bool ShouldCooldown { get; } = shouldCooldown;
    }
}
