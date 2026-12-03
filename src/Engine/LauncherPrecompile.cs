using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;

namespace LauncherVI.Engine;

/// <summary>预编译进度的一段：Percent 来自控制台回执，Current / Total 是那条回执里的计数。</summary>
internal readonly record struct PrecompileProgress(double Percent, int Current, int Total, string Note, int Shaders = 0,
    int Pipelines = 0, int PipelineTotal = 0, int? MinutesLeft = null);

/// <summary>
/// Precompile engine (shader / pipeline warm-up) with a cache folder the launch
/// step reuses. Ports without a precompile step report that instead of failing.
/// </summary>
internal static class LauncherPrecompile
{
    private static readonly Regex Placeholder = new(@"\{([a-zA-Z0-9_]+)\}", RegexOptions.Compiled);
    private static readonly Regex SinglePlaceholder = new(@"^\{[a-zA-Z0-9_]+\}$", RegexOptions.Compiled);
    private static readonly Regex FlagPrefix = new(@"^--?[a-zA-Z]", RegexOptions.Compiled);
    private static readonly HashSet<string> SingleValueFlags = new(StringComparer.Ordinal)
    {
        "--jobs", "--threads", "--console", "--mode",
    };

    /// <summary>
    /// 预编译缓存与「目录 → 着色器位置」是同一份设置：都跟着 <see cref="LauncherSettings.EffectiveShaderDir"/> 走，
    /// 不再有第二套缓存目录。
    /// </summary>
    internal static string ResolveCacheDir(LauncherSettings settings)
    {
        string baseDir = settings.EffectiveShaderDir;
        return settings.Precompile.CacheMode == "perPort" ? Path.Combine(baseDir, "per-port") : baseDir;
    }

    internal static string PortCacheDir(LauncherSettings settings, string repo)
    {
        string baseDir = ResolveCacheDir(settings);
        if (settings.Precompile.CacheMode != "perPort")
            return baseDir;
        return Path.Combine(baseDir, LauncherPaths.Slugify(repo.Replace('/', '-').Replace('\\', '-')));
    }

    internal static (bool Supported, string Reason) Support(LauncherAdapter adapter)
    {
        var preload = adapter.Preload;
        if (preload is null)
            return (false, "该仓库没有提供预编译/着色器预热命令");
        if (preload.Exe.Length == 0)
            return (false, "该仓库没有预编译程序");
        return (true, string.Empty);
    }

    /// <summary>Build the precompile argv + environment without running it.</summary>
    internal static PrecompilePlan BuildPlan(LauncherAdapter adapter, LauncherSettings settings, InstalledPort? installed,
        string gameExe, string cacheDir)
    {
        var (supported, reason) = Support(adapter);
        if (!supported)
            throw new InvalidOperationException(reason);

        var preload = adapter.Preload!;
        string portDir = installed?.PortDir ?? string.Empty;
        if (portDir.Length == 0 || !LauncherPaths.TryResolveFileInside(portDir, preload.Exe, out string exe))
            throw new InvalidOperationException("预编译程序必须是已部署目录内的可执行文件");
        string target = cacheDir.Length > 0 ? cacheDir : PortCacheDir(settings, adapter.Repo);

        int jobCount = settings.Precompile.Jobs;
        var context = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["gameDir"] = settings.GameDir,
            ["gameExe"] = gameExe,
            ["portDir"] = portDir,
            ["cacheDir"] = target,
            ["dataDir"] = LauncherPaths.DataDir,
            ["repo"] = adapter.Repo,
            // 0 means "let the port decide": --jobs 0 is rejected outright, so an
            // unset count must expand to nothing and take its flag with it.
            ["jobs"] = jobCount > 0 ? jobCount.ToString(CultureInfo.InvariantCulture) : string.Empty,
            ["mode"] = settings.Precompile.Mode,
        };

        string Expand(string value) =>
            Placeholder.Replace(value, match => context.TryGetValue(match.Groups[1].Value, out var found) ? found : string.Empty);

        var args = new List<string>();
        foreach (var item in preload.ArgsTemplate)
        {
            string template = item.Literal ?? string.Empty;
            if (template.Length == 0)
                continue;
            string filled = Expand(template);
            if (filled.Length > 0)
            {
                args.Add(filled);
                continue;
            }
            // A placeholder that resolved to nothing must not leave its flag behind:
            // "--jobs" with no value makes clap exit with code 2.
            if (SinglePlaceholder.IsMatch(template) && args.Count > 0 && FlagPrefix.IsMatch(args[^1]))
                args.RemoveAt(args.Count - 1);
        }

        if (context["jobs"].Length > 0 && preload.SupportsJobs && !args.Contains("--jobs"))
            args.AddRange(["--jobs", context["jobs"]]);

        if (preload.SupportsMode)
        {
            if (context["mode"] == "used" && !args.Contains("--used"))
                args.Add("--used");
            else if (context["mode"] == "all" && !args.Contains("--all"))
                args.Add("--all");
        }

        foreach (string extra in settings.Precompile.ExtraArgs)
        {
            string filled = Expand(extra);
            if (filled.Length > 0)
                args.Add(filled);
        }

        // Extra args are appended blindly, so typing "--jobs 8" there would
        // resurrect the duplicate this function exists to avoid.
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var deduped = new List<string>(args.Count);
        for (int index = 0; index < args.Count; index += 1)
        {
            string arg = args[index];
            if (SingleValueFlags.Contains(arg))
            {
                if (!seen.Add(arg))
                {
                    if (index + 1 < args.Count && !args[index + 1].StartsWith('-'))
                        index += 1;
                    continue;
                }
            }
            deduped.Add(arg);
        }

        var env = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (key, value) in preload.Env)
            env[key] = Expand(value);
        var cacheKeys = preload.CacheEnvKeys.Count > 0 ? preload.CacheEnvKeys : ["VICTORY_CACHE_DIR"];
        foreach (string key in cacheKeys)
            env[key] = target;

        return new PrecompilePlan
        {
            Exe = exe,
            Args = deduped,
            Env = env,
            Workdir = portDir,
            CacheDir = target,
            Notes = preload.Notes,
        };
    }

    // 解析逻辑在 LauncherPrecompileParsing（纯函数，可独立测试）；这里保留同名入口给既有调用方。
    internal static (double Percent, string Note)? ParseProgress(string text) => LauncherPrecompileParsing.ParseProgress(text);

    internal static (int Done, int Total, int Percent, int? MinutesLeft)? ParsePipelines(string text) =>
        LauncherPrecompileParsing.ParsePipelines(text);

    internal static int? ParseShaderCount(string text) => LauncherPrecompileParsing.ParseShaderCount(text);

    internal static (int Current, int Total)? ParseCounts(string text) => LauncherPrecompileParsing.ParseCounts(text);

    /// <summary>Run the precompile step for one deployed port.</summary>
    internal static async Task<(bool Ok, string Error, string CacheDir)> RunAsync(LauncherJob job, LauncherAdapter adapter,
        LauncherSettings settings, InstalledPort installed, string gameExe, CancellationToken cancellation,
        IProgress<PrecompileProgress>? progress = null, bool showConsole = false)
    {
        PrecompilePlan plan;
        try
        {
            plan = BuildPlan(adapter, settings, installed, gameExe, PortCacheDir(settings, adapter.Repo));
        }
        catch (InvalidOperationException error)
        {
            return (false, error.Message, string.Empty);
        }

        return await RunPlanAsync(job, plan, cancellation, progress, showConsole).ConfigureAwait(false);
    }

    /// <summary>
    /// 按已展开好的契约计划运行预编译。version.json 路径先把占位符展开成
    /// <see cref="PrecompilePlan"/> 再走这里，进度解析与日志行为与适配器路径完全一致。
    /// </summary>
    internal static async Task<(bool Ok, string Error, string CacheDir)> RunPlanAsync(LauncherJob job,
        PrecompilePlan plan, CancellationToken cancellation, IProgress<PrecompileProgress>? progress = null,
        bool showConsole = false)
    {
        if (!File.Exists(plan.Exe))
            return (false, $"预编译程序不存在：{plan.Exe}", plan.CacheDir);

        LauncherPaths.EnsureDir(plan.CacheDir);
        job.Log($"预编译：{plan.Exe}");
        job.Log($"参数：{LauncherLaunch.DescribeArgv(plan.Args)}");
        job.Log($"缓存目录：{plan.CacheDir}");
        if (plan.Notes.Length > 0)
            job.Log(plan.Notes);
        job.SetProgress(2, "预编译着色器与管线", Path.GetFileName(plan.Exe));

        // 日志模式：输出仍然重定向（进度解析靠它），同时每行转发一份到镜像控制台窗口。
        using var mirror = showConsole
            ? LauncherConsoleMirror.Start(Path.GetFileName(plan.Exe))
            : null;
        if (mirror is not null)
            job.Log("日志模式：预编译输出同时显示在命令行窗口中");
        var startInfo = LauncherProcess.StartInfo(plan.Exe, plan.Args, plan.Workdir, plan.Env);
        using var process = new System.Diagnostics.Process { StartInfo = startInfo, EnableRaisingEvents = true };
        job.Attach(process);
        if (mirror is not null)
        {
            // 日志模式下这个窗口就是控制面：用户把它关掉，就等于要结束这次编译。
            mirror.WindowClosed += () =>
            {
                job.Log("日志模式的命令行窗口被关闭，结束预编译进程");
                LauncherJob.KillTree(process);
            };
        }

        double lastPercent = 0;
        int lines = 0;
        var errorLines = new List<string>();
        var startedAt = DateTime.UtcNow;

        void OnLine(string? raw)
        {
            if (raw is null)
                return;
            string text = raw.TrimEnd();
            if (text.Length == 0)
                return;
            mirror?.Write(text);
            job.Log(text, "debug");
            lines += 1;

            // clap writes its complaints as "error: ..." lines; surfacing them
            // beats a bare exit code the user cannot act on.
            if (Regex.IsMatch(text, "^(error|warning):", RegexOptions.IgnoreCase))
            {
                errorLines.Add(text.Trim());
                if (errorLines.Count > 6)
                    errorLines.RemoveAt(0);
            }

            // 管线阶段要单独判一次：它的回执是 `1,400 of 74,416 pipelines (1 %) about 85 min left`，
            // ParseProgress 里没有能匹配它的形状，会返回 null。如果只在 ParseProgress 成功的分支里
            // 才去解析管线，这条线就永远走不到 —— 界面上「管线预热」的进度会一直不动。
            var pipelineProgress = ParsePipelines(text);
            if (pipelineProgress is { } pipelinesInfo)
            {
                lastPercent = Math.Max(lastPercent, pipelinesInfo.Percent);
                string note = pipelinesInfo.MinutesLeft is { } minutes
                    ? $"{pipelinesInfo.Done}/{pipelinesInfo.Total}（约剩 {minutes} 分钟）"
                    : $"{pipelinesInfo.Done}/{pipelinesInfo.Total}（{pipelinesInfo.Percent}%）";
                job.SetProgress(Math.Min(92, 4 + lastPercent / 100 * 88), "预编译着色器与管线", note);
                progress?.Report(new PrecompileProgress(lastPercent, 0, 0, note, 0,
                    pipelinesInfo.Done, pipelinesInfo.Total, pipelinesInfo.MinutesLeft));
                return;
            }

            var parsed = ParseProgress(text);
            if (parsed is { } progressInfo)
            {
                // Ports reprint older counters; the bar must never move backwards.
                lastPercent = Math.Max(lastPercent, progressInfo.Percent);
                job.SetProgress(Math.Min(92, 4 + lastPercent / 100 * 88), "预编译着色器与管线", progressInfo.Note);
                var counts = ParseCounts(text);
                // Darner 每几千个着色器才打一行 "N shaders in the cache"，这行比 file X of Y 更能说明在动。
                progress?.Report(new PrecompileProgress(lastPercent, counts?.Current ?? 0, counts?.Total ?? 0,
                    progressInfo.Note, ParseShaderCount(text) ?? 0, 0, 0, null));
                return;
            }

            double elapsed = (DateTime.UtcNow - startedAt).TotalSeconds;
            lastPercent = Math.Max(lastPercent, Ramp2(elapsed) * 100);
            job.SetProgress(Math.Min(92, Math.Max(4 + lines * 0.4, 4 + lastPercent / 100 * 88)),
                "预编译着色器与管线", text.Length > 120 ? text[..120] : text);
            progress?.Report(new PrecompileProgress(lastPercent, 0, 0, text));
        }

        // 日志模式把同一份输出也发给镜像窗口；重定向本身一直是开着的。
        process.OutputDataReceived += (_, args) => OnLine(args.Data);
        process.ErrorDataReceived += (_, args) => OnLine(args.Data);

        try
        {
            process.Start();
            // 立刻关掉 stdin：端口看到 EOF 就会走非交互分支，不会卡在提问上。
            try { process.StandardInput.Close(); } catch (InvalidOperationException) { }
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            await process.WaitForExitAsync(cancellation).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            LauncherJob.KillTree(process);
            return (false, "已取消", plan.CacheDir);
        }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return (false, $"无法启动预编译程序：{error.Message}", plan.CacheDir);
        }
        finally
        {
            job.Detach(process);
        }

        if (process.ExitCode != 0)
        {
            string detail = errorLines.Count > 0 ? $"：{errorLines[^1]}" : string.Empty;
            return (false, $"预编译进程退出（代码 {process.ExitCode}）{detail}", plan.CacheDir);
        }

        job.SetProgress(100, "预编译完成", plan.CacheDir);
        job.Log("预编译完成，缓存已就绪");
        return (true, string.Empty, plan.CacheDir);
    }

    private static double Ramp2(double elapsedSeconds) => 1 - Math.Exp(-elapsedSeconds / 180);

    /// <summary>Remove a port's shader cache (used when the port version changes).</summary>
    internal static void ClearCache(LauncherSettings settings, string repo)
    {
        string dir = PortCacheDir(settings, repo);
        if (!Path.IsPathFullyQualified(dir))
            return;

        // Only ever delete inside the data dir or inside a cache dir the user chose.
        bool insideData = LauncherPaths.IsInside(LauncherPaths.DataDir, dir);
        bool insideCustom = settings.ShaderRoot.Length > 0 &&
                            Path.IsPathFullyQualified(settings.ShaderRoot) &&
                            LauncherPaths.IsInside(settings.ShaderRoot, dir);
        if (!insideData && !insideCustom)
            return;
        if (string.Equals(Path.GetFullPath(dir), Path.GetFullPath(LauncherPaths.DataDir), StringComparison.OrdinalIgnoreCase))
            return;

        LauncherPaths.DeleteTree(dir);
    }
}