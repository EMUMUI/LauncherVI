using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using LauncherVI.Engine;
using LauncherVI.Mcp;

namespace LauncherVI.Ai;

internal sealed record AiToolExecutionUpdate(
    string ToolName,
    bool IsCompleted,
    bool Ok,
    string Summary);

internal sealed record AiTurnCallbacks
{
    public Action<string>? OnTextDelta { get; init; }
    public Action<AiToolExecutionUpdate>? OnToolUpdate { get; init; }
    public Action<AiQuotaStatus>? OnQuotaUpdated { get; init; }
    public Action<AiModerationEvent>? OnModeration { get; init; }
}

/// <summary>
/// Unified AI chat orchestrator supporting Official AI (哦鲸鲸) and BYOK (OpenAI / Anthropic / Gemini)
/// with in-process reuse of all 13 <c>LauncherVI --mcp</c> tools and optional Website public read-only MCP tools.
/// Enforces a hard safety cap of <see cref="MaxToolCallRounds"/> tool rounds per user turn.
/// </summary>
internal sealed class AiChatOrchestrator
{
    internal const int MaxToolCallRounds = 6;

    internal delegate Task StreamTurnDelegate(
        IReadOnlyList<AiChatMessage> history,
        JsonArray? mcpTools,
        Action<AiStreamEvent> onEvent,
        CancellationToken ct);

    internal delegate Task<(bool Ok, string ResultJson, string Summary)> ExecuteToolDelegate(
        string toolName,
        JsonObject args,
        CancellationToken ct);

    /// <summary>
    /// Optional in-process protocol dispatcher wired by <c>MainWindow</c> so <c>open_launcher_page</c>,
    /// <c>download_repository</c>, <c>delete_repository</c> (native ContentDialog confirmation!),
    /// and <c>reload-settings</c> execute seamlessly in-process without bypassing any guardrails.
    /// </summary>
    internal Action<LauncherProtocolRequest>? LocalProtocolDispatch { get; set; }

    private readonly List<AiChatMessage> _history = [];
    internal IReadOnlyList<AiChatMessage> History => _history;
    internal string SessionId { get; private set; } = Guid.NewGuid().ToString("N");

    internal void ClearHistory()
    {
        _history.Clear();
        SessionId = Guid.NewGuid().ToString("N");
    }

    internal Task<int> SendUserMessageAsync(
        string userText,
        LauncherAiSettings settings,
        AiTurnCallbacks callbacks,
        CancellationToken ct)
    {
        return SendUserMessageCoreAsync(
            userText,
            settings,
            callbacks,
            streamOverride: null,
            toolOverride: null,
            ct);
    }

    /// <summary>
    /// Testable entry point allowing deterministic mock stream &amp; tool injection
    /// to verify the max-6 tool-call round cap without touching real network or disk.
    /// </summary>
    internal async Task<int> SendUserMessageCoreAsync(
        string userText,
        LauncherAiSettings settings,
        AiTurnCallbacks callbacks,
        StreamTurnDelegate? streamOverride,
        ExecuteToolDelegate? toolOverride,
        CancellationToken ct)
    {
        string trimmed = (userText ?? string.Empty).Trim();
        if (trimmed.Length == 0)
            return 0;

        _history.Add(new AiChatMessage { Role = "user", Content = trimmed });

        JsonArray? combinedTools = null;
        Dictionary<string, string>? websiteToolMap = null;

        if (streamOverride is null)
        {
            combinedTools = await BuildActiveToolsAsync(settings, ct).ConfigureAwait(false);
            if (settings.AllowWebsiteMcp)
            {
                try
                {
                    var webTools = await AiProtocolClient.ListWebsiteMcpToolsAsync(ct).ConfigureAwait(false);
                    if (webTools.Count > 0)
                    {
                        websiteToolMap = new Dictionary<string, string>(StringComparer.Ordinal);
                        combinedTools ??= new JsonArray();
                        foreach (var wt in webTools)
                        {
                            websiteToolMap[wt.Name] = wt.RemoteName;
                            combinedTools.Add(new JsonObject
                            {
                                ["name"] = wt.Name,
                                ["description"] = wt.Description,
                                ["inputSchema"] = wt.InputSchema.DeepClone()
                            });
                        }
                    }
                }
                catch
                {
                    // Website MCP is optional; never block local chat.
                }
            }
        }

        string systemPrompt = BuildByokSystemPrompt(settings);
        string decryptedKey = settings.Mode == AiServiceMode.Custom ? settings.GetDecryptedApiKey() : string.Empty;
        JsonObject? launcherContext = settings.Mode == AiServiceMode.Official ? BuildOfficialLauncherContext() : null;

        int toolRounds = 0;
        while (!ct.IsCancellationRequested)
        {
            var assistantText = new StringBuilder();
            var pendingToolCalls = new List<AiToolCall>();
            AiApiException? streamError = null;

            void HandleEvent(AiStreamEvent ev)
            {
                switch (ev.Kind)
                {
                    case AiStreamEventKind.Delta when !string.IsNullOrEmpty(ev.DeltaText):
                        assistantText.Append(ev.DeltaText);
                        callbacks.OnTextDelta?.Invoke(ev.DeltaText);
                        break;
                    case AiStreamEventKind.ToolCalls when ev.ToolCalls is { Count: > 0 }:
                        pendingToolCalls.AddRange(ev.ToolCalls);
                        break;
                    case AiStreamEventKind.Quota when ev.Quota is not null:
                        callbacks.OnQuotaUpdated?.Invoke(ev.Quota);
                        break;
                    case AiStreamEventKind.Moderation when ev.Moderation is not null:
                        callbacks.OnModeration?.Invoke(ev.Moderation);
                        break;
                    case AiStreamEventKind.Error:
                        streamError = new AiApiException(500, ev.ErrorCode ?? "stream_error", ev.ErrorMessage ?? "AI stream error");
                        break;
                }
            }

            if (streamOverride is not null)
            {
                await streamOverride(_history, combinedTools, HandleEvent, ct).ConfigureAwait(false);
            }
            else if (settings.Mode == AiServiceMode.Official)
            {
                JsonArray? openAiTools = combinedTools is { Count: > 0 }
                    ? AiProtocolParsers.ConvertMcpToolsToOpenAi(combinedTools)
                    : null;
                await AiProtocolClient.StreamOfficialChatAsync(_history, openAiTools, launcherContext, SessionId, HandleEvent, ct).ConfigureAwait(false);
            }
            else
            {
                await AiProtocolClient.StreamCustomChatAsync(
                    settings, decryptedKey, systemPrompt, _history, combinedTools, HandleEvent, ct).ConfigureAwait(false);
            }

            if (streamError is not null)
                throw streamError;

            _history.Add(new AiChatMessage
            {
                Role = "assistant",
                Content = assistantText.ToString(),
                ToolCalls = pendingToolCalls.Count > 0 ? pendingToolCalls : null
            });

            if (pendingToolCalls.Count == 0)
                break;

            if (toolRounds >= MaxToolCallRounds)
            {
                string capNotice = $"\n\n[已达到单轮工具调用上限 ({MaxToolCallRounds} 轮)，已停止继续调用以防止异常消耗。]";
                callbacks.OnTextDelta?.Invoke(capNotice);
                break;
            }

            toolRounds++;
            foreach (var call in pendingToolCalls)
            {
                ct.ThrowIfCancellationRequested();
                JsonObject parsedArgs = ParseArgsObject(call.ArgumentsJson);
                callbacks.OnToolUpdate?.Invoke(new AiToolExecutionUpdate(call.Name, IsCompleted: false, Ok: true, Summary: "执行中…"));

                bool ok;
                string resultJson;
                string summary;
                if (toolOverride is not null)
                {
                    (ok, resultJson, summary) = await toolOverride(call.Name, parsedArgs, ct).ConfigureAwait(false);
                }
                else
                {
                    (ok, resultJson, summary) = await ExecuteInProcessToolAsync(call.Name, parsedArgs, settings, websiteToolMap, ct).ConfigureAwait(false);
                }

                callbacks.OnToolUpdate?.Invoke(new AiToolExecutionUpdate(call.Name, IsCompleted: true, Ok: ok, Summary: summary));
                _history.Add(new AiChatMessage
                {
                    Role = "tool",
                    ToolCallId = call.Id,
                    ToolName = call.Name,
                    Content = resultJson
                });
            }
        }

        return toolRounds;
    }

    private static Task<JsonArray?> BuildActiveToolsAsync(LauncherAiSettings settings, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!settings.AllowLauncherTools)
            return Task.FromResult<JsonArray?>(null);
        return Task.FromResult<JsonArray?>(McpToolDefinitions.BuildToolsArray());
    }

    private async Task<(bool Ok, string ResultJson, string Summary)> ExecuteInProcessToolAsync(
        string toolName,
        JsonObject args,
        LauncherAiSettings settings,
        Dictionary<string, string>? websiteToolMap,
        CancellationToken ct)
    {
        // Website public read-only MCP tool
        if (websiteToolMap is not null && websiteToolMap.TryGetValue(toolName, out string? remoteName))
        {
            if (!settings.AllowWebsiteMcp)
                return (false, "{\"ok\":false,\"error\":\"website_mcp_disabled\"}", "已禁用官网公开资料查询");

            string webResult = await AiProtocolClient.CallWebsiteMcpAsync(remoteName, args, ct).ConfigureAwait(false);
            return (true, webResult, $"官网资料 · {remoteName}");
        }

        // Local Launcher VI MCP tools (all 13 tools)
        if (!settings.AllowLauncherTools || !McpToolDefinitions.IsKnownTool(toolName))
            return (false, "{\"ok\":false,\"error\":\"tool_disabled_or_unknown\"}", "工具未启用或未知");

        // In-process GUI protocol actions (NEVER bypass native ContentDialog confirmation for delete_repository!)
        if (LocalProtocolDispatch is not null)
        {
            if (toolName == "delete_repository")
            {
                string repoId = args["repoId"]?.GetValue<string>()?.Trim() ?? string.Empty;
                if (!LauncherProtocol.IsSafeRepoId(repoId))
                    return (false, "{\"ok\":false,\"error\":\"invalid_repo_id\"}", "仓库 ID 格式无效");
                LocalProtocolDispatch(new LauncherProtocolRequest(LauncherProtocolActivation.DeleteRepo, Target: repoId));
                string payload = new JsonObject
                {
                    ["ok"] = true,
                    ["action"] = "delete_repository_confirmation_opened",
                    ["repoId"] = repoId,
                    ["message"] = "已在启动器中弹出原生确认窗口，等待用户物理确认删除。"
                }.ToJsonString();
                return (true, payload, $"已弹出确认窗 ({repoId})");
            }

            if (toolName == "open_launcher_page")
            {
                string rawPage = args["page"]?.GetValue<string>()?.Trim() ?? string.Empty;
                if (!LauncherProtocol.TryNormalizePage(rawPage, out string canonical))
                    return (false, "{\"ok\":false,\"error\":\"invalid_page\"}", "页面不在白名单内");
                LocalProtocolDispatch(new LauncherProtocolRequest(LauncherProtocolActivation.OpenPage, Target: canonical));
                string payload = new JsonObject
                {
                    ["ok"] = true,
                    ["page"] = canonical
                }.ToJsonString();
                return (true, payload, $"已打开 {canonical}");
            }

            if (toolName == "download_repository")
            {
                string repoId = args["repoId"]?.GetValue<string>()?.Trim() ?? string.Empty;
                if (!LauncherProtocol.IsSafeRepoId(repoId))
                    return (false, "{\"ok\":false,\"error\":\"invalid_repo_id\"}", "仓库 ID 格式无效");
                string? version = args["version"]?.GetValue<string>()?.Trim();
                string? source = args["source"]?.GetValue<string>()?.Trim();
                LocalProtocolDispatch(new LauncherProtocolRequest(LauncherProtocolActivation.DownloadRepo, Target: repoId, Version: version, Source: source));
                string payload = new JsonObject
                {
                    ["ok"] = true,
                    ["repoId"] = repoId
                }.ToJsonString();
                return (true, payload, $"已打开下载页 ({repoId})");
            }
        }

        // All other tools execute directly via McpToolExecutor (preserving .bak backups, guards, and sanitization)
        McpToolResult mcpRes = await McpToolExecutor.ExecuteAsync(toolName, args, ct).ConfigureAwait(false);
        if (!mcpRes.IsError && toolName is "update_settings" or "update_repo_config")
        {
            LocalProtocolDispatch?.Invoke(new LauncherProtocolRequest(LauncherProtocolActivation.ReloadSettings));
        }

        string json = mcpRes.Payload.ToJsonString();
        string shortSummary = mcpRes.IsError
            ? (mcpRes.Payload["message"]?.GetValue<string>() ?? "执行失败")
            : toolName switch
            {
                "update_settings" => "已更新并热重载设置",
                "update_repo_config" => "已更新仓库配置",
                "manage_shader_cache" => "已完成着色器缓存操作",
                "backup_saves" => "已完成存档备份",
                _ => "已完成"
            };
        return (!mcpRes.IsError, json, shortSummary);
    }

    private static JsonObject ParseArgsObject(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return new JsonObject();
        try
        {
            return JsonNode.Parse(raw) as JsonObject ?? new JsonObject();
        }
        catch (JsonException)
        {
            return new JsonObject();
        }
    }

    private static string BuildByokSystemPrompt(LauncherAiSettings settings)
    {
        var sb = new StringBuilder();
        sb.AppendLine("你是 Launcher VI（GTA VI PC 移植版启动器）的内置 AI 助手。");
        sb.AppendLine("回答应简洁、准确、友好，默认使用简体中文（除非用户使用其他语言）。");
        if (settings.AllowLauncherTools)
            sb.AppendLine("你可以调用启动器内置工具来查询状态、排查日志/崩溃、检查更新、管理着色器缓存、备份存档、修改设置或打开页面。删除仓库必须由用户通过原生确认弹窗手动确认。");
        if (settings.AllowWebsiteMcp)
            sb.AppendLine("你也可以调用 site_* 工具查询官网公开资料（FPS 数据、常见排障、创意工坊等）。");
        return sb.ToString();
    }

    private static JsonObject BuildOfficialLauncherContext()
    {
        try
        {
            var s = LauncherSettingsStore.Reload();
            return new JsonObject
            {
                ["launcherVersion"] = LauncherBuildInfo.DisplayVersion,
                ["language"] = s.Ui.Language,
                ["activeRepo"] = s.Ui.SelectedRepo,
                ["selectedVersion"] = s.Ui.SelectedVersion
            };
        }
        catch
        {
            return new JsonObject { ["launcherVersion"] = LauncherBuildInfo.DisplayVersion };
        }
    }
}
