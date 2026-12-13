// Deterministic boundary doubles. The production orchestrator and tool definitions are linked unchanged;
// no provider traffic, user settings, GUI dispatch or real MCP writes are performed by these checks.
using System.Text.Json.Nodes;
using LauncherVI.Ai;

namespace LauncherVI
{
    internal static class LauncherBuildInfo { internal const string DisplayVersion = "test"; }
}
namespace LauncherVI.Engine
{
    internal sealed record AiCheckUi(string Language = "en", string SelectedRepo = "test/repo", string SelectedVersion = "test");
    internal sealed record AiCheckSettings { internal AiCheckUi Ui { get; } = new(); }
    internal static class LauncherSettingsStore { internal static AiCheckSettings Reload() => new(); }
}
namespace LauncherVI.Mcp
{
    internal static class McpFileTools { internal const int MaxTextBytes = 64 * 1024; }
    internal static class McpLocalPath { internal const int MaxLength = 1024; }
    internal sealed record McpToolResult(JsonObject Payload, bool IsError = false);
    internal static class McpToolExecutor
    {
        internal static Task<McpToolResult> ExecuteAsync(string name, JsonObject args, McpFileSession session, CancellationToken ct) =>
            throw new InvalidOperationException("Unexpected real MCP execution in an AI snapshot test.");
    }
}
namespace LauncherVI.Ai
{
    internal enum AiServiceMode { Official, Custom }
    internal enum AiCustomProtocol { OpenAi, Anthropic, Gemini }
    internal sealed record LauncherAiSettings
    {
        internal static readonly LauncherAiSettings Defaults = new();
        internal AiServiceMode Mode { get; init; }
        internal bool AllowLauncherTools { get; init; } = true;
        internal bool AllowWebsiteMcp { get; init; }
        internal LauncherVI.Mcp.McpFileAccessMode FileAccessMode { get; init; } = LauncherVI.Mcp.McpFileAccessMode.Ask;
        internal string GetDecryptedApiKey() => string.Empty;
    }
    internal static class AiProtocolClient
    {
        internal static AiChatOrchestrator.StreamTurnDelegate? StreamHandler { get; set; }
        internal static Task StreamOfficialChatAsync(IReadOnlyList<AiChatMessage> messages, JsonArray? tools,
            JsonObject? context, string? sessionId, Action<AiStreamEvent> callback, CancellationToken ct) =>
            (StreamHandler ?? throw new InvalidOperationException("No test stream configured"))(messages, tools, callback, ct);
        internal static Task StreamCustomChatAsync(LauncherAiSettings settings, string key, string systemPrompt,
            IReadOnlyList<AiChatMessage> messages, JsonArray? tools, Action<AiStreamEvent> callback, CancellationToken ct) =>
            (StreamHandler ?? throw new InvalidOperationException("No test stream configured"))(messages, tools, callback, ct);
        internal static Task<IReadOnlyList<AiWebsiteToolDef>> ListWebsiteMcpToolsAsync(CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<AiWebsiteToolDef>>([]);
        internal static Task<string> CallWebsiteMcpAsync(string name, JsonObject args, CancellationToken ct) =>
            throw new InvalidOperationException("Unexpected website MCP request in a snapshot test.");
    }
}
