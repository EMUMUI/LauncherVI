using System.Text;
using System.Text.Json.Nodes;
using LauncherVI.Ai;
using LauncherVI.Mcp;

internal static class AiLocalCapabilitiesChecks
{
    internal static async Task RunAsync(Action<bool, string> check)
    {
        string root = Path.Combine(Path.GetTempPath(), "ai-local-capabilities-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        string skillsRoot = Path.Combine(root, ".agents", "skills");
        string AddSkill(string id, string text)
        {
            string dir = Path.Combine(skillsRoot, id);
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "SKILL.md"), text, new UTF8Encoding(false));
            return dir;
        }
        AiLocalCapabilitiesSnapshot Scan() => AiLocalCapabilities.ScanInstalledSkills(root, CancellationToken.None);
        string ReadSkill(AiLocalCapabilitiesSnapshot snapshot, string id) =>
            JsonNode.Parse(snapshot.ExecuteSkillTool("read_local_skill", new JsonObject { ["id"] = id }).ResultJson)?["content"]?.GetValue<string>() ?? "";
        try
        {
            var missing = Scan();
            check(missing.SkillsDirectoryMissing && missing.SkillCount == 0 && missing.ToolCount == McpToolDefinitions.BuildToolsArray().Count,
                "Missing Skills directory preserves every compiled MCP definition");
            AddSkill("launcher-test", "# installed skill\nv1 get_local_hardware");
            var v1 = Scan();
            check(!v1.SkillsDirectoryMissing && v1.SkillCount == 1 && v1.SkippedCount == 0, "Installed SKILL.md is discovered");
            check(ReadSkill(v1, "launcher-test").Contains("v1 get_local_hardware"), "Skill tool reads full allowlisted snapshot content");
            check(v1.BuildToolsArray().Count == v1.ToolCount + 2, "AI catalog adds two read-only Skill tools without changing external MCP registration");
            check(v1.BuildToolsArray().Any(t => t?["name"]?.GetValue<string>() == "get_local_hardware"), "Hardware MCP definition is preserved");
            var schemas = v1.BuildToolsArray();
            check(schemas.Where(t => t?["name"]?.GetValue<string>() is "list_local_skills" or "read_local_skill")
                .All(t => t?["annotations"]?["readOnlyHint"]?.GetValue<bool>() == true), "Skill tools declare read-only annotations");
            schemas.Clear();
            check(v1.BuildToolsArray().Count > 2, "Returned tool arrays cannot mutate the shared catalog");
            var list = v1.ExecuteSkillTool("list_local_skills", new());
            check(list.Ok && list.ResultJson.Contains("launcher-test") && !list.ResultJson.Contains(root), "Skill listing exposes ids, not private paths");
            foreach (string bad in new[] { "../launcher-test", Path.Combine(skillsRoot, "launcher-test", "SKILL.md"), "not-installed", "LAUNCHER-TEST" })
            {
                var result = v1.ExecuteSkillTool("read_local_skill", new() { ["id"] = bad });
                check(!result.Ok && !result.ResultJson.Contains(bad), "Unknown/path-like Skill id is denied without echoing input");
            }
            check(!v1.ExecuteSkillTool("read_local_skill", new() { ["id"] = 42 }).Ok, "Wrong-type Skill id fails closed");
            AddSkill("launcher-test", "# installed skill\nv2");
            var v2 = Scan();
            check(ReadSkill(v2, "launcher-test").Contains("v2") && ReadSkill(v1, "launcher-test").Contains("v1"), "Reloaded content is fresh while active snapshots remain immutable");
            Directory.Delete(Path.Combine(skillsRoot, "launcher-test"), true);
            check(Scan().SkillCount == 0 && ReadSkill(v1, "launcher-test").Contains("v1"), "Removed Skill disappears only from later snapshots");
            AddSkill("oversized", new string('x', AiLocalCapabilities.MaxSkillBytes + 1));
            AddSkill("empty", "  \n");
            string invalid = AddSkill("bad-utf8", "ok");
            File.WriteAllBytes(Path.Combine(invalid, "SKILL.md"), [0xFF, 0xFE, 0xFF]);
            AddSkill("bad id", "not a safe id");
            Directory.CreateDirectory(Path.Combine(skillsRoot, "no-markdown"));
            var badFiles = Scan();
            check(badFiles.SkillCount == 0 && badFiles.SkippedCount == 5, "Oversized, empty, invalid UTF-8, unsafe-id and missing-markdown entries are skipped");
            AddSkill("valid", "# valid\n用中文排障 get_local_hardware");
            var partial = Scan();
            check(partial.SkillCount == 1 && partial.SkippedCount == 5, "One invalid Skill never blocks unrelated valid Skills");
            using (var cancelled = new CancellationTokenSource())
            {
                cancelled.Cancel();
                bool threw = false;
                try { AiLocalCapabilities.ScanInstalledSkills(root, cancelled.Token); }
                catch (OperationCanceledException) { threw = true; }
                check(threw, "Cancelled scan does not publish a half-built snapshot");
            }
            string longContent = string.Concat(Enumerable.Repeat("中文排障🧭\n", 1200));
            AddSkill("long-unicode", longContent);
            var longSnapshot = Scan();
            var reconstructed = new StringBuilder();
            int offset = 0, pages = 0;
            bool bounded = true;
            do
            {
                var page = longSnapshot.ExecuteSkillTool("read_local_skill", new() { ["id"] = "long-unicode", ["offset"] = offset });
                bounded &= page.Ok && page.ResultJson.Length <= 22_000;
                var payload = JsonNode.Parse(page.ResultJson)!;
                reconstructed.Append(payload["content"]!.GetValue<string>());
                pages++;
                if (payload["nextOffset"] is null) break;
                offset = payload["nextOffset"]!.GetValue<int>();
            } while (pages < 20);
            check(bounded && pages > 1, "Long Unicode Skill pages stay below the official tool-message encoded length cap");
            check(reconstructed.ToString() == longContent, "Paged Skill reads preserve complete text and surrogate pairs without silent truncation");
            foreach (JsonNode badOffset in new JsonNode[] { JsonValue.Create(-1)!, JsonValue.Create(1_000_000)!, JsonValue.Create("not-an-offset")! })
                check(!longSnapshot.ExecuteSkillTool("read_local_skill", new() { ["id"] = "long-unicode", ["offset"] = badOffset }).Ok,
                    "Invalid Skill continuation offset fails closed");
            for (int i = 0; i < 40; i++) AddSkill($"bounded-{i:D2}", "# small skill");
            check(Scan().SkillCount <= AiLocalCapabilities.MaxSkillCount && Scan().SkippedCount > 0, "Scan enforces a Skill count cap with visible partial status");
            // Reparse-point checks are conditional on OS permission to create symbolic links.
            string linked = Path.Combine(skillsRoot, "linked");
            try
            {
                Directory.CreateSymbolicLink(linked, Path.Combine(skillsRoot, "valid"));
                check(!Scan().ExecuteSkillTool("read_local_skill", new() { ["id"] = "linked" }).Ok, "Linked Skill directory is rejected");
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
            {
                Console.WriteLine("[SKIP] Symbolic-link creation unavailable on this test host");
            }
            finally { if (Directory.Exists(linked)) Directory.Delete(linked); }
        }
        finally { Directory.Delete(root, true); }

        // Exercise actual orchestrator turns (not the previous hand-written cap simulation), with a fake transport only.
        string liveRoot = Path.Combine(AppContext.BaseDirectory, ".agents", "skills");
        string liveId = "ai-reload-check-" + Guid.NewGuid().ToString("N");
        string liveDir = Path.Combine(liveRoot, liveId);
        Directory.CreateDirectory(liveDir);
        string liveFile = Path.Combine(liveDir, "SKILL.md");
        try
        {
            File.WriteAllText(liveFile, "live-v1");
            var sharedV1 = await AiChatOrchestrator.ReloadLocalCapabilitiesAsync();
            check(ReadSkill(sharedV1, liveId) == "live-v1", "Settings reload entry point scans the current installation, not the repository cwd");
            check(sharedV1.SkillsPath == liveRoot, "Reload returns the actual current installation path");
            var orchestrator = new AiChatOrchestrator();
            int streams = 0;
            bool definitionsSeen = false;
            AiProtocolClient.StreamHandler = async (history, tools, onEvent, ct) =>
            {
                streams++;
                definitionsSeen |= tools?.Any(t => t?["function"]?["name"]?.GetValue<string>() == "read_local_skill") == true;
                if (streams == 1)
                {
                    File.WriteAllText(liveFile, "live-v2");
                    await AiChatOrchestrator.ReloadLocalCapabilitiesAsync(ct);
                    onEvent(new AiStreamEvent(AiStreamEventKind.ToolCalls) { ToolCalls = [new AiToolCall("read", "read_local_skill", new JsonObject { ["id"] = liveId }.ToJsonString())] });
                }
                else onEvent(new AiStreamEvent(AiStreamEventKind.Delta) { DeltaText = "complete" });
            };
            await orchestrator.SendUserMessageAsync("read installed skill", LauncherAiSettings.Defaults, new(), CancellationToken.None);
            check(definitionsSeen, "Official provider receives discoverable read_local_skill tool definition");
            check(orchestrator.History.Any(m => m.Role == "tool" && m.Content.Contains("live-v1")), "Reload during an active official turn does not replace its Skill snapshot");
            check(ReadSkill(AiLocalCapabilities.Current, liveId) == "live-v2", "Reload publishes fresh data for the next turn without process restart");
            AiProtocolClient.StreamHandler = (history, tools, onEvent, ct) =>
            {
                if (history.Last().Role == "user")
                    onEvent(new AiStreamEvent(AiStreamEventKind.ToolCalls) { ToolCalls = [new AiToolCall("next", "read_local_skill", new JsonObject { ["id"] = liveId }.ToJsonString())] });
                else onEvent(new AiStreamEvent(AiStreamEventKind.Delta) { DeltaText = "done" });
                return Task.CompletedTask;
            };
            await orchestrator.SendUserMessageAsync("read refreshed skill", LauncherAiSettings.Defaults, new(), CancellationToken.None);
            check(orchestrator.History.Last(m => m.Role == "tool").Content.Contains("live-v2"), "Current conversation reads updated Skill on the very next user turn");
            var disabled = new AiChatOrchestrator();
            await disabled.SendUserMessageAsync("tool disabled", LauncherAiSettings.Defaults with { AllowLauncherTools = false }, new(), CancellationToken.None);
            check(disabled.History.Any(m => m.Role == "tool" && m.Content.Contains("launcher_tools_disabled")), "Disabled local-tools permission blocks Skill content reads");
            var byok = new AiChatOrchestrator();
            bool byokTools = false;
            AiProtocolClient.StreamHandler = (_, tools, onEvent, _) =>
            {
                byokTools = tools?.Any(t => t?["name"]?.GetValue<string>() == "read_local_skill") == true;
                onEvent(new AiStreamEvent(AiStreamEventKind.Delta) { DeltaText = "BYOK" });
                return Task.CompletedTask;
            };
            await byok.SendUserMessageAsync("custom", LauncherAiSettings.Defaults with { Mode = AiServiceMode.Custom }, new(), CancellationToken.None);
            check(byokTools && byok.History.All(m => !m.Content.Contains("Ramirinko")), "BYOK receives refreshed tools without the official disclosure being injected into model history");
            var cap = new AiChatOrchestrator();
            int actualExecutions = 0;
            await cap.SendUserMessageCoreAsync("bounded loop", LauncherAiSettings.Defaults, new(),
                (_, _, onEvent, _) => { onEvent(new AiStreamEvent(AiStreamEventKind.ToolCalls) { ToolCalls = [new AiToolCall("loop", "list_local_skills", "{}")] }); return Task.CompletedTask; },
                (_, _, _) => { actualExecutions++; return Task.FromResult((true, "{}", "ok")); }, CancellationToken.None);
            check(actualExecutions == AiChatOrchestrator.MaxToolCallRounds, "Actual production orchestrator preserves its six-round safety cap");
            var beforeCancel = AiLocalCapabilities.Current;
            using var cts = new CancellationTokenSource(); cts.Cancel();
            try { await AiChatOrchestrator.ReloadLocalCapabilitiesAsync(cts.Token); }
            catch (OperationCanceledException) { }
            check(ReferenceEquals(beforeCancel, AiLocalCapabilities.Current), "Cancelled refresh preserves the last published snapshot");
            // Only our uniquely owned test directory is changed. A file at a Skill-directory
            // location forces a safe IO failure without altering permissions or installed data.
            string savedLiveDir = liveDir + "-saved";
            Directory.Move(liveDir, savedLiveDir);
            File.WriteAllText(liveDir, "not a directory");
            try
            {
                // The invalid child is a partial scan, not a fatal refresh: no raw exception is exposed.
                var partialReload = await AiChatOrchestrator.ReloadLocalCapabilitiesAsync();
                check(!partialReload.ExecuteSkillTool("read_local_skill", new() { ["id"] = liveId }).Ok,
                    "A removed/non-directory Skill cannot be read from a refreshed catalog");
            }
            finally { File.Delete(liveDir); Directory.Move(savedLiveDir, liveDir); }
            await AiChatOrchestrator.ReloadLocalCapabilitiesAsync();
            string oldSession = orchestrator.SessionId;
            orchestrator.ClearHistory();
            check(orchestrator.History.Count == 0 && orchestrator.SessionId != oldSession, "New conversation clears history and rotates session identity");
        }
        finally
        {
            AiProtocolClient.StreamHandler = null;
            Directory.Delete(liveDir, true);
            await AiChatOrchestrator.ReloadLocalCapabilitiesAsync();
        }
    }
}
