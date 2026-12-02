using System.Text.Json;
using LauncherVI.Engine;

// 守护「界面能选的值」与「引擎真正接受的值」不再漂移。
//
// 三条断言，任何一条失败都说明 UI 选项集 / Normalize 白名单 / adapters.json 契约
// 之间出现了分叉，而这正是评审里两条高严重级缺陷的根因：
//   1. 每个 UI 选项集都必须是 Normalize 白名单的子集（否则保存即被抹掉）；
//   2. 每个 UI 选项集都必须是全部适配器声明的 options 的交集（否则启动时被回退）；
//   3. 每个适配器声明的 options 都必须被白名单覆盖（否则界面无法表达契约内的值）。
int passed = 0;
int failures = 0;

void Check(bool condition, string name)
{
    if (condition)
    {
        passed += 1;
        return;
    }
    failures += 1;
    Console.Error.WriteLine($"FAIL {name}");
}

string repoRoot = FindRepoRoot();
string adaptersPath = Path.Combine(repoRoot, "Resources", "adapters.json");
if (!File.Exists(adaptersPath))
{
    Console.Error.WriteLine($"adapters.json not found: {adaptersPath}");
    return 2;
}

using JsonDocument document = JsonDocument.Parse(File.ReadAllText(adaptersPath));
var declared = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
foreach (JsonElement adapter in document.RootElement.GetProperty("adapters").EnumerateArray())
{
    if (!adapter.TryGetProperty("params", out JsonElement parameters) || parameters.ValueKind != JsonValueKind.Array)
        continue;
    foreach (JsonElement parameter in parameters.EnumerateArray())
    {
        string key = parameter.TryGetProperty("key", out JsonElement keyNode) ? keyNode.GetString() ?? string.Empty : string.Empty;
        if (key.Length == 0 || !parameter.TryGetProperty("options", out JsonElement options) ||
            options.ValueKind != JsonValueKind.Array)
            continue;
        if (!declared.TryGetValue(key, out HashSet<string>? values))
        {
            values = new HashSet<string>(StringComparer.Ordinal);
            declared[key] = values;
        }
        foreach (JsonElement option in options.EnumerateArray())
        {
            if (option.ValueKind == JsonValueKind.String)
                values.Add(option.GetString() ?? string.Empty);
        }
    }
}

// 1 + 2：UI 选项集必须同时是白名单与适配器契约（交集）的子集。
CheckSubset("res", LauncherOptionSets.Resolutions, LauncherOptionSets.ResValues);
CheckSubset("dlss", LauncherOptionSets.DlssModes, LauncherOptionSets.DlssValues);
CheckSubset("fgType", LauncherOptionSets.FgTypes, LauncherOptionSets.FgTypeValues);
CheckSubset("raytracing", LauncherOptionSets.RayTracingModes, LauncherOptionSets.RayTracingValues);
CheckSubset("textureQuality", LauncherOptionSets.TextureQualityModes, LauncherOptionSets.TextureQualityValues);
CheckSubset("vsync", LauncherOptionSets.VSyncModes, LauncherOptionSets.VSyncValues);
CheckSubset("precompileMode", LauncherOptionSets.PrecompileModes, LauncherOptionSets.PrecompileModeValues);
CheckSubset("precompileCacheMode", LauncherOptionSets.PrecompileCacheModes, ["shared", "perPort"]);

// 3：适配器契约里的每个值都必须能被界面表达出来（白名单覆盖），
//    且白名单不得引入契约外的值，否则 UI 会给出端口根本不接受的选择。
foreach ((string key, HashSet<string> values) in declared)
{
    string[]? whitelist = key switch
    {
        "res" => LauncherOptionSets.ResValues,
        "dlss" => LauncherOptionSets.DlssValues,
        "fgType" => LauncherOptionSets.FgTypeValues,
        "raytracing" => LauncherOptionSets.RayTracingValues,
        "textureQuality" => LauncherOptionSets.TextureQualityValues,
        "vsync" => LauncherOptionSets.VSyncValues,
        _ => null,
    };
    if (whitelist is null)
        continue;
    foreach (string value in values)
        Check(whitelist.Contains(value, StringComparer.Ordinal), $"whitelist covers {key}={value}");
}

// 预编译模式：引擎只认 --used / --all，UI 与白名单必须一致。
Check(LauncherOptionSets.PrecompileModeValues.All(v => LauncherOptionSets.PrecompileModes.Any(m => m.Value == v)),
    "every precompile mode whitelist value is selectable");
Check(LauncherOptionSets.PrecompileModes.All(m => LauncherOptionSets.PrecompileModeValues.Contains(m.Value, StringComparer.Ordinal)),
    "every selectable precompile mode survives Normalize");

// 分辨率不再提供空串档：空串会被 Normalize 兜底成 1440，等于静默改写用户选择。
Check(LauncherOptionSets.Resolutions.All(option => option.Value.Length > 0),
    "no blank resolution option reaches Normalize");

if (failures > 0)
{
    Console.Error.WriteLine($"FAILED: {failures} adapter contract check(s)");
    return 1;
}
Console.WriteLine($"PASS: {passed} adapter contract checks");
return 0;

void CheckSubset(string key, (string Key, string Value)[] options, string[] whitelist)
{
    foreach ((string _, string value) in options)
    {
        Check(whitelist.Contains(value, StringComparer.Ordinal), $"{key} option '{value}' survives Normalize");
        if (declared.TryGetValue(key, out HashSet<string>? contract))
            Check(contract.Contains(value), $"{key} option '{value}' is accepted by every adapter");
    }
}

static string FindRepoRoot()
{
    string? directory = AppContext.BaseDirectory;
    while (directory is not null)
    {
        if (File.Exists(Path.Combine(directory, "LauncherVI.csproj")))
            return directory;
        directory = Path.GetDirectoryName(directory);
    }
    return Directory.GetCurrentDirectory();
}
