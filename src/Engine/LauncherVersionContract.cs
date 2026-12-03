using System.Globalization;
using System.IO;

namespace LauncherVI.Engine;

/// <summary>
/// 展开 version.json 契约时用到的路径与用户设置。
/// 所有占位符都从这里取值，缺项一律落到空字符串，绝不把 <c>{...}</c> 原样交给进程。
/// </summary>
internal sealed class VersionContractContext
{
    internal string InstallDir { get; init; } = string.Empty;
    internal string GameDir { get; init; } = string.Empty;
    internal string GameExe { get; init; } = string.Empty;
    internal string CacheDir { get; init; } = string.Empty;
    internal string DataDir { get; init; } = string.Empty;
    internal string UserCacheDir { get; init; } = string.Empty;
    internal string RepoSlug { get; init; } = string.Empty;

    /// <summary>用户覆盖的设置值（key → 值）；没有覆盖时用版本声明的默认值。</summary>
    internal IReadOnlyDictionary<string, string> Overrides { get; init; } =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
}

/// <summary>
/// version.json 契约展开器：把 <c>{installDir}</c>、<c>{setting:resolution}</c> 这类占位符换成真实值，
/// 产出 argv 数组、环境变量与工作目录。这里只做字符串替换，不经 shell，每个参数都是独立 argv 项。
/// </summary>
internal static class LauncherVersionContract
{
    /// <summary>单条模板展开；未知占位符换成空串，避免把 <c>{gameDir}</c> 这种当参数传下去。</summary>
    internal static string Expand(string? template, VersionContractContext context,
        IReadOnlyDictionary<string, string>? settings = null)
    {
        if (string.IsNullOrEmpty(template))
            return string.Empty;

        string text = template;
        text = text.Replace("{installDir}", context.InstallDir, StringComparison.OrdinalIgnoreCase);
        text = text.Replace("{gameDir}", context.GameDir, StringComparison.OrdinalIgnoreCase);
        text = text.Replace("{gameExe}", context.GameExe, StringComparison.OrdinalIgnoreCase);
        text = text.Replace("{cacheDir}", context.CacheDir, StringComparison.OrdinalIgnoreCase);
        text = text.Replace("{dataDir}", context.DataDir, StringComparison.OrdinalIgnoreCase);
        text = text.Replace("{userCacheDir}", context.UserCacheDir, StringComparison.OrdinalIgnoreCase);
        text = text.Replace("{repoSlug}", context.RepoSlug, StringComparison.OrdinalIgnoreCase);

        if (settings is { Count: > 0 })
        {
            foreach ((string key, string value) in settings)
            {
                text = text.Replace("{setting:" + key + "}", value, StringComparison.OrdinalIgnoreCase);
            }
        }

        // 兜底：剩下的 {xxx} 一律清掉，别让占位符漏进命令行。
        if (text.Contains('{', StringComparison.Ordinal) && text.Contains('}', StringComparison.Ordinal))
            text = System.Text.RegularExpressions.Regex.Replace(text, @"\{[A-Za-z:_\-\.]+\}", string.Empty);

        return text;
    }

    internal static IReadOnlyList<string> ExpandAll(IEnumerable<string>? items, VersionContractContext context,
        IReadOnlyDictionary<string, string>? settings = null)
    {
        if (items is null)
            return [];
        var result = new List<string>();
        foreach (string item in items)
        {
            string expanded = Expand(item, context, settings);
            if (expanded.Length > 0 || item.Length == 0)
                result.Add(expanded);
        }
        return result;
    }

    /// <summary>版本声明的设置表 → key/当前值（默认值 + 用户覆盖），占位符已展开。</summary>
    internal static IReadOnlyDictionary<string, string> ResolveSettings(RepositoryVersion version,
        VersionContractContext context)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (RepositorySetting setting in version.Settings)
        {
            if (setting.Key.Length == 0)
                continue;
            string raw = context.Overrides.TryGetValue(setting.Key, out string? overridden) && overridden.Length > 0
                ? overridden
                : setting.DefaultValue;
            values[setting.Key] = Expand(raw, context, values);
        }
        return values;
    }

    /// <summary>
    /// 版本的启动契约：exe 取安装目录里的 entryPoint，参数/环境/工作目录按占位符展开。
    /// 契约不可用（没有 launch 或没有可执行文件名）时返回 null 并给出原因。
    /// </summary>
    internal static LaunchPlan? BuildLaunchPlan(RepositoryVersion version, VersionContractContext context,
        out string error)
    {
        error = string.Empty;
        RepositoryLaunchSpec launch = version.Launch;
        if (launch.Executable.Length == 0)
        {
            error = "version.json 没有声明启动程序";
            return null;
        }

        var settings = ResolveSettings(version, context);
        string exe = Expand(launch.Executable, context, settings);
        if (exe.Length == 0)
        {
            error = "version.json 的启动程序占位符展开为空";
            return null;
        }
        if (!Path.IsPathFullyQualified(exe))
            exe = Path.Combine(context.InstallDir, exe);
        exe = Path.GetFullPath(exe);

        string workdir = Expand(launch.WorkingDirectory, context, settings);
        if (workdir.Length == 0)
            workdir = Path.GetDirectoryName(exe) ?? context.InstallDir;
        else if (!Path.IsPathFullyQualified(workdir))
            workdir = Path.Combine(context.InstallDir, workdir);

        var env = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach ((string key, string value) in launch.Environment)
        {
            string expanded = Expand(value, context, settings);
            if (key.Length > 0 && expanded.Length > 0)
                env[key] = expanded;
        }
        ApplySettings(version, context, settings, env, out List<string> settingArgs);

        // 顺序是「契约参数 → 设置派生开关」：子命令必须在前，子命令自己的选项在后
        // （darner.exe play <exe> --res 1440 合法；--res 1440 play 会被 clap 拒绝）。
        var args = new List<string>();
        foreach (string argument in ExpandAll(launch.Arguments, context, settings))
            args.Add(argument);
        args.AddRange(settingArgs);
        // 着色器缓存目录：设置表里有就用手表的，否则用 shaderCache.defaultPath。
        string cacheDir = ResolveShaderCacheDir(version, context, settings);
        if (cacheDir.Length > 0)
        {
            string variable = version.ShaderCache.EnvironmentVariable;
            if (variable.Length > 0 && !env.ContainsKey(variable))
                env[variable] = cacheDir;
        }

        return new LaunchPlan
        {
            Exe = exe,
            Args = args,
            Workdir = workdir,
            Env = env,
        };
    }

    /// <summary>
    /// 版本的预编译契约：shaderCache.precompile 优先；exe 仍然是安装目录里的 entryPoint，
    /// 参数 / 工作目录 / 环境按占位符展开。
    /// </summary>
    internal static PrecompilePlan? BuildPrecompilePlan(RepositoryVersion version, VersionContractContext context,
        out string error)
    {
        error = string.Empty;
        RepositoryPrecompileSpec? precompile = version.ShaderCache.Precompile;
        if (precompile is null)
        {
            error = "version.json 没有声明预编译契约";
            return null;
        }
        if (version.Executable?.EntryPoint is not { Length: > 0 } entryPoint)
        {
            error = "version.json 没有声明 entryPoint，无法定位预编译程序";
            return null;
        }

        var settings = ResolveSettings(version, context);
        string exe = Path.Combine(context.InstallDir, entryPoint);
        string workdir = Expand(precompile.WorkingDirectory, context, settings);
        if (workdir.Length == 0)
            workdir = context.InstallDir;
        else if (!Path.IsPathFullyQualified(workdir))
            workdir = Path.Combine(context.InstallDir, workdir);

        var env = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach ((string key, string value) in precompile.Environment)
        {
            string expanded = Expand(value, context, settings);
            if (key.Length > 0 && expanded.Length > 0)
                env[key] = expanded;
        }
        ApplySettings(version, context, settings, env, out _);

        string cacheDir = ResolveShaderCacheDir(version, context, settings);
        string variable = version.ShaderCache.EnvironmentVariable;
        if (variable.Length > 0 && !env.ContainsKey(variable) && cacheDir.Length > 0)
            env[variable] = cacheDir;

        return new PrecompilePlan
        {
            Exe = exe,
            Args = [.. ExpandAll(precompile.Arguments, context, settings)],
            Workdir = workdir,
            Env = env,
            CacheDir = cacheDir.Length > 0 ? cacheDir : context.CacheDir,
            Notes = $"契约：version.json shaderCache.precompile（{entryPoint}）",
        };
    }

    /// <summary>着色器缓存目录：设置表里的 path 值优先，其次 shaderCache.defaultPath，最后回落到缓存目录。</summary>
    internal static string ResolveShaderCacheDir(RepositoryVersion version, VersionContractContext context,
        IReadOnlyDictionary<string, string> settings)
    {
        string key = version.ShaderCache.SettingKey;
        if (key.Length > 0 && settings.TryGetValue(key, out string? value) && value.Length > 0)
            return value;

        string fallback = Expand(version.ShaderCache.DefaultPath, context, settings);
        return fallback.Length > 0 ? fallback : context.CacheDir;
    }

    /// <summary>把设置表应用到环境变量与参数上；bool 用 1/0，其余按声明的 name/value 拼。</summary>
    private static void ApplySettings(RepositoryVersion version, VersionContractContext context,
        IReadOnlyDictionary<string, string> settings, Dictionary<string, string> environment,
        out List<string> arguments)
    {
        arguments = [];
        foreach (RepositorySetting setting in version.Settings)
        {
            if (setting.Key.Length == 0 || !settings.TryGetValue(setting.Key, out string? value) || value.Length == 0)
                continue;

            RepositorySettingApply apply = setting.Apply;
            if (apply.Kind.Length == 0)
                continue;

            if (string.Equals(apply.Kind, "environment", StringComparison.OrdinalIgnoreCase))
            {
                if (apply.Name.Length > 0)
                    environment[apply.Name] = value;
                continue;
            }

            if (!string.Equals(apply.Kind, "argument", StringComparison.OrdinalIgnoreCase))
                continue;

            if (string.Equals(setting.Type, "boolean", StringComparison.OrdinalIgnoreCase))
            {
                if (!IsTruthy(value))
                    continue;
                string flag = apply.Value.Length > 0 ? apply.Value : apply.Name;
                if (flag.Length > 0)
                    arguments.Add(flag);
                continue;
            }

            // select / integer / path：apply.name 是开关名，apply.value 可覆盖取值（例如固定写死的档位）。
            if (apply.Name.Length > 0)
            {
                arguments.Add(apply.Name);
                arguments.Add(apply.Value.Length > 0 ? Expand(apply.Value, context, settings) : value);
            }
            else if (apply.Value.Length > 0)
            {
                arguments.Add(Expand(apply.Value, context, settings));
            }
        }
    }

    private static bool IsTruthy(string value) =>
        value is "1" or "true" or "True" or "TRUE" or "yes" or "on";

    /// <summary>数值/布尔默认值统一转成字符串，便于占位符替换与界面显示。</summary>
    internal static string NormalizeDefault(System.Text.Json.Nodes.JsonNode? node)
    {
        if (node is null)
            return string.Empty;
        if (node is System.Text.Json.Nodes.JsonValue value)
        {
            if (value.TryGetValue(out bool flag))
                return flag ? "true" : "false";
            if (value.TryGetValue(out int number))
                return number.ToString(CultureInfo.InvariantCulture);
            if (value.TryGetValue(out double real))
                return real.ToString("0.###", CultureInfo.InvariantCulture);
            if (value.TryGetValue(out string? text))
                return text ?? string.Empty;
        }
        return node.ToJsonString();
    }
}
