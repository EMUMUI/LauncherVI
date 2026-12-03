using LauncherVI.Engine;

// 「管线预热不更新进度」的回归检查。
// 关键事实：管线回执 `1,400 of 74,416 pipelines (1 %) about 85 min left` 在 ParseProgress 里
// 匹配不到任何形状（返回 null）。所以只要解析逻辑把管线判断挂在 ParseProgress 成功之后，
// 这条线就永远走不到 —— 这正是之前那个 bug。这里把两个函数的行为钉死。
int failures = 0;

void Check(string name, bool ok, string detail)
{
    Console.WriteLine($"{(ok ? "PASS" : "FAIL")}  {name}  {detail}");
    if (!ok)
        failures++;
}

string[] pipelineLines =
[
    "1,400 of 74,416 pipelines (1 %) about 85 min left",
    "74,416 of 74,416 pipelines (100 %)",
];

foreach (string line in pipelineLines)
{
    var pipelines = LauncherPrecompileParsing.ParsePipelines(line);
    var progress = LauncherPrecompileParsing.ParseProgress(line);
    Check($"ParsePipelines 认得「{line}」", pipelines is not null,
        pipelines is null ? "返回 null（不该）" : $"done={pipelines.Value.Done} total={pipelines.Value.Total} percent={pipelines.Value.Percent}");
    Check($"ParseProgress 对它返回 null（这就是当初漏判的原因）", progress is null,
        progress is null ? "null，符合预期" : $"返回了 {progress}");
}

// 管线百分比是按 done/total 算的，且能带出「约剩几分钟」。
var withEta = LauncherPrecompileParsing.ParsePipelines("1,400 of 74,416 pipelines (1 %) about 85 min left");
Check("百分位按 done/total 兜底", withEta?.Percent == 1, $"percent={withEta?.Percent}");
Check("能解析出剩余分钟", withEta?.MinutesLeft == 85, $"minutesLeft={withEta?.MinutesLeft}");

// 反过来：着色器那几行不能被子串误判成管线。
foreach (string line in new[] { "file 12 of 345", "1200 shaders in the cache", "(3.2 %, 41.5% of bytes)" })
    Check($"「{line}」不会被当成管线", LauncherPrecompileParsing.ParsePipelines(line) is null, "null");

Console.WriteLine(failures == 0 ? "ALL PASS" : $"{failures} FAILED");
return failures == 0 ? 0 : 1;
