using System.Diagnostics;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using LauncherVI.Engine;

namespace LauncherVI.Ai;

/// <summary>
/// HTTP + SSE streaming client for Official Launcher AI (哦鲸鲸),
/// BYOK providers (OpenAI-compatible / Anthropic / Google Gemini),
/// and Website Public Read-Only Remote MCP (<c>/mcp</c>).
/// Always respects <see cref="LauncherConnectionHttp"/> proxy settings.
/// </summary>
internal static class AiProtocolClient
{
    private const string PrimarySiteOrigin = "https://vi.ramirinko.top";
    private const string MirrorSiteOrigin = "https://vix.ramirinko.top";

    private static readonly object ClientGate = new();
    private static HttpClient? _httpClient;
    private static string _httpSignature = string.Empty;

    /// <summary>Optional hook wired by MainWindow to silently renew an expired Bearer token once on HTTP 401.</summary>
    internal static Func<CancellationToken, Task<bool>>? TryRenewTokenAsync { get; set; }

    private static HttpClient GetHttpClient()
    {
        var conn = LauncherConnectionRuntime.Settings;
        var (mode, address) = conn.ProxyFor(LauncherNetworkScope.PublicWebsite);
        string sig = $"{mode}|{address}";
        lock (ClientGate)
        {
            if (_httpClient is null || !string.Equals(_httpSignature, sig, StringComparison.Ordinal))
            {
                var handler = LauncherConnectionHttp.CreateHandler(conn, LauncherNetworkScope.PublicWebsite);
                handler.AllowAutoRedirect = true;
                handler.MaxAutomaticRedirections = 4;
                handler.ConnectTimeout = TimeSpan.FromSeconds(15);
                var client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
                client.DefaultRequestHeaders.UserAgent.ParseAdd(LauncherNet.UserAgent);
                _httpClient = client;
                _httpSignature = sig;
            }
            return _httpClient;
        }
    }

    private static IReadOnlyList<Uri> ResolveOfficialOrigins()
    {
        var list = new List<Uri>(2);
        string? explicitAi = Environment.GetEnvironmentVariable("LAUNCHER_AI_ORIGIN");
        if (!string.IsNullOrWhiteSpace(explicitAi) && Uri.TryCreate(explicitAi.Trim(), UriKind.Absolute, out var aiUri))
        {
            list.Add(aiUri);
            return list;
        }

        Uri primary = LauncherData.ServiceOrigin("LAUNCHER_SITE_ORIGIN", PrimarySiteOrigin);
        list.Add(primary);
        if (string.Equals(primary.Host, "vi.ramirinko.top", StringComparison.OrdinalIgnoreCase))
            list.Add(new Uri(MirrorSiteOrigin));
        return list;
    }

    // ── Official AI (哦鲸鲸) ───────────────────────────────────────────────

    internal static async Task<AiQuotaStatus> GetOfficialQuotaAsync(CancellationToken ct)
    {
        string? token = LauncherAuth.AccessToken;
        if (string.IsNullOrWhiteSpace(token))
        {
            return new AiQuotaStatus
            {
                Ok = false,
                ErrorCode = "auth_required",
                ErrorMessage = "请先登录启动器账号以使用官方 AI（哦鲸鲸）。"
            };
        }

        var client = GetHttpClient();
        Exception? lastNetworkError = null;
        bool renewedOnce = false;

        foreach (Uri origin in ResolveOfficialOrigins())
        {
            while (true)
            {
                try
                {
                    using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    timeoutCts.CancelAfter(TimeSpan.FromSeconds(12));

                    using var req = new HttpRequestMessage(HttpMethod.Get, new Uri(origin, "/api/launcher-ai/quota"));
                    req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                    req.Headers.TryAddWithoutValidation("X-Launcher-Machine-Id", LauncherAiMachineId.GetMachineId());

                    using var resp = await client.SendAsync(req, HttpCompletionOption.ResponseContentRead, timeoutCts.Token).ConfigureAwait(false);
                    if ((int)resp.StatusCode == 401 && !renewedOnce && TryRenewTokenAsync is not null)
                    {
                        renewedOnce = true;
                        if (await TryRenewTokenAsync(ct).ConfigureAwait(false))
                        {
                            string? fresh = LauncherAuth.AccessToken;
                            if (!string.IsNullOrWhiteSpace(fresh))
                            {
                                token = fresh;
                                continue;
                            }
                        }
                    }
                    string body = await resp.Content.ReadAsStringAsync(timeoutCts.Token).ConfigureAwait(false);
                    return AiProtocolParsers.ParseQuotaJson(body, (int)resp.StatusCode);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException)
                {
                    lastNetworkError = ex;
                    break;
                }
            }
        }

        return new AiQuotaStatus
        {
            Ok = false,
            ErrorCode = "network_error",
            ErrorMessage = lastNetworkError?.Message ?? "无法连接官网 AI 服务。"
        };
    }

    internal static async Task StreamOfficialChatAsync(
        IReadOnlyList<AiChatMessage> messages,
        JsonArray? openAiTools,
        JsonObject? launcherContext,
        string? sessionId,
        Action<AiStreamEvent> onEvent,
        CancellationToken ct)
    {
        string? token = LauncherAuth.AccessToken;
        if (string.IsNullOrWhiteSpace(token))
            throw new AiApiException(401, "auth_required", "请先登录启动器账号以使用官方 AI（哦鲸鲸）。");

        var payload = new JsonObject
        {
            ["messages"] = BuildOpenAiMessages(systemPrompt: null, messages),
            ["stream"] = true
        };
        if (!string.IsNullOrWhiteSpace(sessionId))
            payload["sessionId"] = sessionId;
        if (openAiTools is { Count: > 0 })
            payload["tools"] = openAiTools.DeepClone();
        if (launcherContext is not null)
            payload["launcherContext"] = launcherContext.DeepClone();

        string jsonBody = payload.ToJsonString();
        var client = GetHttpClient();
        Exception? lastNetworkError = null;
        bool renewedOnce = false;

        foreach (Uri origin in ResolveOfficialOrigins())
        {
            while (true)
            {
                try
                {
                    using var req = new HttpRequestMessage(HttpMethod.Post, new Uri(origin, "/api/launcher-ai/chat"))
                    {
                        Content = new StringContent(jsonBody, Encoding.UTF8, "application/json")
                    };
                    req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                    req.Headers.TryAddWithoutValidation("X-Launcher-Machine-Id", LauncherAiMachineId.GetMachineId());
                    req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));

                    using var resp = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                    if ((int)resp.StatusCode == 401 && !renewedOnce && TryRenewTokenAsync is not null)
                    {
                        renewedOnce = true;
                        if (await TryRenewTokenAsync(ct).ConfigureAwait(false))
                        {
                            string? fresh = LauncherAuth.AccessToken;
                            if (!string.IsNullOrWhiteSpace(fresh))
                            {
                                token = fresh;
                                continue;
                            }
                        }
                    }
                    if (!resp.IsSuccessStatusCode)
                    {
                        string errBody = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                        throw AiProtocolParsers.ParseErrorPayload((int)resp.StatusCode, errBody);
                    }

                    string? contentType = resp.Content.Headers.ContentType?.MediaType;
                    if (string.Equals(contentType, "application/json", StringComparison.OrdinalIgnoreCase))
                    {
                        string raw = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                        EmitOfficialJsonResponse(raw, onEvent);
                        return;
                    }

                    await ReadSseStreamAsync(resp, (evtName, data) =>
                    {
                        var parsed = AiProtocolParsers.ParseOfficialSseEvent(evtName, data);
                        if (parsed is not null)
                            onEvent(parsed);
                    }, ct).ConfigureAwait(false);
                    return;
                }
                catch (AiApiException)
                {
                    throw;
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex) when (ex is HttpRequestException or IOException)
                {
                    lastNetworkError = ex;
                    break;
                }
            }
        }

        throw new AiApiException(0, "network_error", lastNetworkError?.Message ?? "连接官方 AI 服务失败。");
    }

    private static void EmitOfficialJsonResponse(string rawJson, Action<AiStreamEvent> onEvent)
    {
        if (JsonNode.Parse(rawJson) is not JsonObject obj)
            return;
        if (obj["content"] is JsonValue cv && cv.TryGetValue(out string? content) && !string.IsNullOrEmpty(content))
            onEvent(new AiStreamEvent(AiStreamEventKind.Delta, DeltaText: content));
        if (obj["tool_calls"] is JsonArray)
        {
            var tcEvt = AiProtocolParsers.ParseOfficialSseEvent("tool_calls", rawJson);
            if (tcEvt is not null)
                onEvent(tcEvt);
        }
        if (obj["quota"] is JsonObject qObj)
            onEvent(new AiStreamEvent(AiStreamEventKind.Quota, Quota: AiProtocolParsers.ParseQuotaObject(qObj, 200)));
        onEvent(new AiStreamEvent(AiStreamEventKind.Done, FinishReason: "stop"));
    }

    // ── BYOK Custom API (OpenAI / Anthropic / Gemini) ─────────────────────

    internal static async Task StreamCustomChatAsync(
        LauncherAiSettings settings,
        string apiKey,
        string systemPrompt,
        IReadOnlyList<AiChatMessage> messages,
        JsonArray? mcpTools,
        Action<AiStreamEvent> onEvent,
        CancellationToken ct)
    {
        string baseUrl = ValidateCustomBaseUrl(settings.CustomBaseUrl);
        string model = settings.CustomModel.Trim();
        if (string.IsNullOrWhiteSpace(model))
            throw new AiApiException(400, "missing_model", "请先填写或拉取模型名称。");

        switch (settings.CustomProtocol)
        {
            case AiCustomProtocol.Anthropic:
                await StreamAnthropicAsync(baseUrl, apiKey, model, systemPrompt, messages, mcpTools, onEvent, ct).ConfigureAwait(false);
                break;
            case AiCustomProtocol.Gemini:
                await StreamGeminiAsync(baseUrl, apiKey, model, systemPrompt, messages, mcpTools, onEvent, ct).ConfigureAwait(false);
                break;
            default:
                await StreamOpenAiAsync(baseUrl, apiKey, model, systemPrompt, messages, mcpTools, onEvent, ct).ConfigureAwait(false);
                break;
        }
    }

    private static async Task StreamOpenAiAsync(
        string baseUrl,
        string apiKey,
        string model,
        string systemPrompt,
        IReadOnlyList<AiChatMessage> messages,
        JsonArray? mcpTools,
        Action<AiStreamEvent> onEvent,
        CancellationToken ct)
    {
        string url = BuildOpenAiEndpoint(baseUrl, "chat/completions");
        var payload = new JsonObject
        {
            ["model"] = model,
            ["messages"] = BuildOpenAiMessages(systemPrompt, messages),
            ["stream"] = true
        };
        if (mcpTools is { Count: > 0 })
            payload["tools"] = AiProtocolParsers.ConvertMcpToolsToOpenAi(mcpTools);

        using var req = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json")
        };
        if (!string.IsNullOrWhiteSpace(apiKey))
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));

        var client = GetHttpClient();
        using var resp = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
        {
            string err = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            throw AiProtocolParsers.ParseErrorPayload((int)resp.StatusCode, err);
        }

        var accumulators = new Dictionary<int, AiToolCallAccumulator>();
        await ReadSseStreamAsync(resp, (_, data) =>
        {
            foreach (var ev in AiProtocolParsers.ParseOpenAiSseData(data, accumulators))
                onEvent(ev);
        }, ct).ConfigureAwait(false);
    }

    private static async Task StreamAnthropicAsync(
        string baseUrl,
        string apiKey,
        string model,
        string systemPrompt,
        IReadOnlyList<AiChatMessage> messages,
        JsonArray? mcpTools,
        Action<AiStreamEvent> onEvent,
        CancellationToken ct)
    {
        string url = BuildAnthropicEndpoint(baseUrl, "messages");
        var payload = new JsonObject
        {
            ["model"] = model,
            ["max_tokens"] = 2048,
            ["system"] = systemPrompt,
            ["messages"] = BuildAnthropicMessages(messages),
            ["stream"] = true
        };
        if (mcpTools is { Count: > 0 })
            payload["tools"] = AiProtocolParsers.ConvertMcpToolsToAnthropic(mcpTools);

        using var req = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json")
        };
        if (!string.IsNullOrWhiteSpace(apiKey))
            req.Headers.TryAddWithoutValidation("x-api-key", apiKey);
        req.Headers.TryAddWithoutValidation("anthropic-version", "2023-06-01");
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));

        var client = GetHttpClient();
        using var resp = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
        {
            string err = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            throw AiProtocolParsers.ParseErrorPayload((int)resp.StatusCode, err);
        }

        var accumulators = new Dictionary<int, AiToolCallAccumulator>();
        await ReadSseStreamAsync(resp, (evtName, data) =>
        {
            foreach (var ev in AiProtocolParsers.ParseAnthropicSseEvent(evtName, data, accumulators))
                onEvent(ev);
        }, ct).ConfigureAwait(false);
    }

    private static async Task StreamGeminiAsync(
        string baseUrl,
        string apiKey,
        string model,
        string systemPrompt,
        IReadOnlyList<AiChatMessage> messages,
        JsonArray? mcpTools,
        Action<AiStreamEvent> onEvent,
        CancellationToken ct)
    {
        string cleanModel = model.StartsWith("models/", StringComparison.OrdinalIgnoreCase)
            ? model["models/".Length..]
            : model;
        string url = $"{baseUrl.TrimEnd('/')}/v1beta/models/{Uri.EscapeDataString(cleanModel)}:streamGenerateContent?alt=sse";

        var payload = new JsonObject
        {
            ["systemInstruction"] = new JsonObject
            {
                ["parts"] = new JsonArray { new JsonObject { ["text"] = systemPrompt } }
            },
            ["contents"] = BuildGeminiContents(messages)
        };
        if (mcpTools is { Count: > 0 })
            payload["tools"] = AiProtocolParsers.ConvertMcpToolsToGemini(mcpTools);

        using var req = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json")
        };
        if (!string.IsNullOrWhiteSpace(apiKey))
            req.Headers.TryAddWithoutValidation("x-goog-api-key", apiKey);

        var client = GetHttpClient();
        using var resp = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
        {
            string err = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            throw AiProtocolParsers.ParseErrorPayload((int)resp.StatusCode, err);
        }

        int callCounter = 0;
        await ReadSseStreamAsync(resp, (_, data) =>
        {
            foreach (var ev in AiProtocolParsers.ParseGeminiSseData(data, ref callCounter))
                onEvent(ev);
        }, ct).ConfigureAwait(false);
    }

    internal static async Task<IReadOnlyList<string>> FetchModelsAsync(
        LauncherAiSettings settings,
        string apiKey,
        CancellationToken ct)
    {
        string baseUrl = ValidateCustomBaseUrl(settings.CustomBaseUrl);
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(15));

        string url = settings.CustomProtocol switch
        {
            AiCustomProtocol.Anthropic => BuildAnthropicEndpoint(baseUrl, "models"),
            AiCustomProtocol.Gemini => $"{baseUrl.TrimEnd('/')}/v1beta/models",
            _ => BuildOpenAiEndpoint(baseUrl, "models")
        };

        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        if (!string.IsNullOrWhiteSpace(apiKey))
        {
            if (settings.CustomProtocol == AiCustomProtocol.Anthropic)
            {
                req.Headers.TryAddWithoutValidation("x-api-key", apiKey);
                req.Headers.TryAddWithoutValidation("anthropic-version", "2023-06-01");
            }
            else if (settings.CustomProtocol == AiCustomProtocol.Gemini)
            {
                req.Headers.TryAddWithoutValidation("x-goog-api-key", apiKey);
            }
            else
            {
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
            }
        }

        var client = GetHttpClient();
        using var resp = await client.SendAsync(req, HttpCompletionOption.ResponseContentRead, timeoutCts.Token).ConfigureAwait(false);
        string body = await resp.Content.ReadAsStringAsync(timeoutCts.Token).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
            throw AiProtocolParsers.ParseErrorPayload((int)resp.StatusCode, body);

        var models = new List<string>();
        if (JsonNode.Parse(body) is JsonObject root)
        {
            if (root["data"] is JsonArray dataArr)
            {
                foreach (var item in dataArr)
                {
                    if (item is JsonObject m && m["id"] is JsonValue idv && idv.TryGetValue(out string? id) && !string.IsNullOrWhiteSpace(id))
                        models.Add(id);
                }
            }
            else if (root["models"] is JsonArray gemArr)
            {
                foreach (var item in gemArr)
                {
                    if (item is JsonObject m && m["name"] is JsonValue nv && nv.TryGetValue(out string? name) && !string.IsNullOrWhiteSpace(name))
                    {
                        string clean = name.StartsWith("models/", StringComparison.OrdinalIgnoreCase) ? name["models/".Length..] : name;
                        models.Add(clean);
                    }
                }
            }
        }

        return models.Distinct(StringComparer.Ordinal).OrderBy(m => m, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    internal static async Task<AiConnectionTestResult> TestConnectionAsync(
        LauncherAiSettings settings,
        string apiKey,
        CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(18));

            var reply = new StringBuilder();
            var testMessages = new[] { new AiChatMessage { Role = "user", Content = "Reply with OK only." } };
            await StreamCustomChatAsync(
                settings,
                apiKey,
                "You are a connectivity test. Reply with OK.",
                testMessages,
                mcpTools: null,
                ev =>
                {
                    if (ev.Kind == AiStreamEventKind.Delta && !string.IsNullOrEmpty(ev.DeltaText))
                        reply.Append(ev.DeltaText);
                    else if (ev.Kind == AiStreamEventKind.Error)
                        throw new AiApiException(500, ev.ErrorCode ?? "stream_error", ev.ErrorMessage ?? "Stream error");
                },
                timeoutCts.Token).ConfigureAwait(false);

            sw.Stop();
            string preview = reply.ToString().Trim();
            if (preview.Length > 48)
                preview = preview[..48] + "…";
            return new AiConnectionTestResult(true, (int)sw.ElapsedMilliseconds, string.IsNullOrEmpty(preview) ? "OK" : preview);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            sw.Stop();
            return new AiConnectionTestResult(false, (int)sw.ElapsedMilliseconds, ex.Message);
        }
    }

    // ── Website Public Read-Only Remote MCP (/mcp) ────────────────────────

    private static IReadOnlyList<AiWebsiteToolDef>? _cachedWebsiteTools;
    private static DateTimeOffset _websiteToolsCachedAt;

    internal static async Task<IReadOnlyList<AiWebsiteToolDef>> ListWebsiteMcpToolsAsync(CancellationToken ct)
    {
        if (_cachedWebsiteTools is not null && DateTimeOffset.UtcNow - _websiteToolsCachedAt < TimeSpan.FromMinutes(15))
            return _cachedWebsiteTools;

        var rpcBody = new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = 1,
            ["method"] = "tools/list",
            ["params"] = new JsonObject()
        }.ToJsonString();

        JsonObject? response = await SendWebsiteMcpRpcAsync(rpcBody, ct).ConfigureAwait(false);
        var list = new List<AiWebsiteToolDef>();
        if (response?["result"] is JsonObject res && res["tools"] is JsonArray arr)
        {
            foreach (var node in arr)
            {
                if (node is not JsonObject tool)
                    continue;
                string? remoteName = tool["name"]?.GetValue<string>();
                if (string.IsNullOrWhiteSpace(remoteName))
                    continue;
                string desc = tool["description"]?.GetValue<string>() ?? "Website public read-only MCP tool.";
                var schema = tool["inputSchema"] as JsonObject ?? new JsonObject { ["type"] = "object", ["properties"] = new JsonObject() };
                list.Add(new AiWebsiteToolDef("site_" + remoteName, remoteName, "[官网公开资料] " + desc, (JsonObject)schema.DeepClone()));
            }
        }

        _cachedWebsiteTools = list;
        _websiteToolsCachedAt = DateTimeOffset.UtcNow;
        return list;
    }

    internal static async Task<string> CallWebsiteMcpAsync(string remoteToolName, JsonObject args, CancellationToken ct)
    {
        var rpcBody = new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = 2,
            ["method"] = "tools/call",
            ["params"] = new JsonObject
            {
                ["name"] = remoteToolName,
                ["arguments"] = args.DeepClone()
            }
        }.ToJsonString();

        JsonObject? response = await SendWebsiteMcpRpcAsync(rpcBody, ct).ConfigureAwait(false);
        if (response is null)
            return "{\"ok\":false,\"error\":\"website_mcp_unreachable\"}";

        if (response["result"] is JsonObject res)
        {
            if (res["content"] is JsonArray content && content.Count > 0 && content[0] is JsonObject first &&
                first["text"] is JsonValue tv && tv.TryGetValue(out string? text) && !string.IsNullOrWhiteSpace(text))
                return text;
            return res.ToJsonString();
        }

        return response.ToJsonString();
    }

    private static async Task<JsonObject?> SendWebsiteMcpRpcAsync(string rpcBody, CancellationToken ct)
    {
        var client = GetHttpClient();
        foreach (Uri origin in ResolveOfficialOrigins())
        {
            try
            {
                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeoutCts.CancelAfter(TimeSpan.FromSeconds(12));

                using var req = new HttpRequestMessage(HttpMethod.Post, new Uri(origin, "/mcp"))
                {
                    Content = new StringContent(rpcBody, Encoding.UTF8, "application/json")
                };
                req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

                using var resp = await client.SendAsync(req, HttpCompletionOption.ResponseContentRead, timeoutCts.Token).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode)
                    continue;
                string raw = await resp.Content.ReadAsStringAsync(timeoutCts.Token).ConfigureAwait(false);
                if (JsonNode.Parse(raw) is JsonObject obj)
                    return obj;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                // Try mirror fallback.
            }
        }
        return null;
    }

    // ── Helpers ───────────────────────────────────────────────────────────

    private static string ValidateCustomBaseUrl(string raw)
    {
        string trimmed = (raw ?? string.Empty).Trim().TrimEnd('/');
        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
            throw new AiApiException(400, "invalid_base_url", "自定义 API Base URL 格式无效（需以 http:// 或 https:// 开头）。");
        return trimmed;
    }

    private static string BuildOpenAiEndpoint(string baseUrl, string suffix)
    {
        string clean = baseUrl.TrimEnd('/');
        if (clean.EndsWith("/v1", StringComparison.OrdinalIgnoreCase))
            return $"{clean}/{suffix}";
        return $"{clean}/v1/{suffix}";
    }

    private static string BuildAnthropicEndpoint(string baseUrl, string suffix)
    {
        string clean = baseUrl.TrimEnd('/');
        if (clean.EndsWith("/v1", StringComparison.OrdinalIgnoreCase))
            return $"{clean}/{suffix}";
        return $"{clean}/v1/{suffix}";
    }

    private static JsonArray BuildOpenAiMessages(string? systemPrompt, IReadOnlyList<AiChatMessage> messages)
    {
        var arr = new JsonArray();
        if (!string.IsNullOrWhiteSpace(systemPrompt))
        {
            arr.Add(new JsonObject
            {
                ["role"] = "system",
                ["content"] = systemPrompt
            });
        }

        foreach (var msg in messages)
        {
            if (msg.Role == "tool")
            {
                arr.Add(new JsonObject
                {
                    ["role"] = "tool",
                    ["tool_call_id"] = msg.ToolCallId ?? "call_0",
                    ["content"] = msg.Content
                });
                continue;
            }

            var obj = new JsonObject
            {
                ["role"] = msg.Role,
                ["content"] = msg.Content
            };
            if (msg.Role == "assistant" && msg.ToolCalls is { Count: > 0 })
            {
                var tcArr = new JsonArray();
                foreach (var tc in msg.ToolCalls)
                {
                    tcArr.Add(new JsonObject
                    {
                        ["id"] = tc.Id,
                        ["type"] = "function",
                        ["function"] = new JsonObject
                        {
                            ["name"] = tc.Name,
                            ["arguments"] = tc.ArgumentsJson
                        }
                    });
                }
                obj["tool_calls"] = tcArr;
            }
            arr.Add(obj);
        }
        return arr;
    }

    private static JsonArray BuildAnthropicMessages(IReadOnlyList<AiChatMessage> messages)
    {
        var arr = new JsonArray();
        foreach (var msg in messages)
        {
            if (msg.Role == "assistant" && msg.ToolCalls is { Count: > 0 })
            {
                var contentArr = new JsonArray();
                if (!string.IsNullOrEmpty(msg.Content))
                    contentArr.Add(new JsonObject { ["type"] = "text", ["text"] = msg.Content });
                foreach (var tc in msg.ToolCalls)
                {
                    JsonNode inputNode;
                    try { inputNode = JsonNode.Parse(tc.ArgumentsJson) ?? new JsonObject(); }
                    catch { inputNode = new JsonObject(); }
                    contentArr.Add(new JsonObject
                    {
                        ["type"] = "tool_use",
                        ["id"] = tc.Id,
                        ["name"] = tc.Name,
                        ["input"] = inputNode
                    });
                }
                arr.Add(new JsonObject { ["role"] = "assistant", ["content"] = contentArr });
            }
            else if (msg.Role == "tool")
            {
                arr.Add(new JsonObject
                {
                    ["role"] = "user",
                    ["content"] = new JsonArray
                    {
                        new JsonObject
                        {
                            ["type"] = "tool_result",
                            ["tool_use_id"] = msg.ToolCallId ?? "toolu_0",
                            ["content"] = msg.Content
                        }
                    }
                });
            }
            else
            {
                arr.Add(new JsonObject
                {
                    ["role"] = msg.Role == "assistant" ? "assistant" : "user",
                    ["content"] = msg.Content
                });
            }
        }
        return arr;
    }

    private static JsonArray BuildGeminiContents(IReadOnlyList<AiChatMessage> messages)
    {
        var arr = new JsonArray();
        foreach (var msg in messages)
        {
            if (msg.Role == "assistant")
            {
                var parts = new JsonArray();
                if (!string.IsNullOrEmpty(msg.Content))
                    parts.Add(new JsonObject { ["text"] = msg.Content });
                if (msg.ToolCalls is { Count: > 0 })
                {
                    foreach (var tc in msg.ToolCalls)
                    {
                        JsonNode argsNode;
                        try { argsNode = JsonNode.Parse(tc.ArgumentsJson) ?? new JsonObject(); }
                        catch { argsNode = new JsonObject(); }
                        parts.Add(new JsonObject
                        {
                            ["functionCall"] = new JsonObject
                            {
                                ["name"] = tc.Name,
                                ["args"] = argsNode
                            }
                        });
                    }
                }
                arr.Add(new JsonObject { ["role"] = "model", ["parts"] = parts });
            }
            else if (msg.Role == "tool")
            {
                arr.Add(new JsonObject
                {
                    ["role"] = "user",
                    ["parts"] = new JsonArray
                    {
                        new JsonObject
                        {
                            ["functionResponse"] = new JsonObject
                            {
                                ["name"] = msg.ToolName ?? "tool",
                                ["response"] = new JsonObject { ["result"] = msg.Content }
                            }
                        }
                    }
                });
            }
            else
            {
                arr.Add(new JsonObject
                {
                    ["role"] = "user",
                    ["parts"] = new JsonArray { new JsonObject { ["text"] = msg.Content } }
                });
            }
        }
        return arr;
    }

    private static async Task ReadSseStreamAsync(
        HttpResponseMessage response,
        Action<string, string> onEvent,
        CancellationToken ct)
    {
        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var reader = new StreamReader(stream, Encoding.UTF8);

        string currentEvent = string.Empty;
        var dataLines = new StringBuilder();

        while (!ct.IsCancellationRequested)
        {
            string? line = await reader.ReadLineAsync(ct).ConfigureAwait(false);
            if (line is null)
            {
                if (dataLines.Length > 0)
                    onEvent(currentEvent, dataLines.ToString());
                break;
            }

            if (line.Length == 0)
            {
                if (dataLines.Length > 0)
                {
                    onEvent(currentEvent, dataLines.ToString());
                    dataLines.Clear();
                }
                currentEvent = string.Empty;
                continue;
            }

            if (line.StartsWith(':'))
                continue;

            if (line.StartsWith("event:", StringComparison.Ordinal))
            {
                currentEvent = line["event:".Length..].Trim();
            }
            else if (line.StartsWith("data:", StringComparison.Ordinal))
            {
                string payload = line["data:".Length..];
                if (payload.StartsWith(' '))
                    payload = payload[1..];
                if (dataLines.Length > 0)
                    dataLines.Append('\n');
                dataLines.Append(payload);
            }
        }
    }
}
