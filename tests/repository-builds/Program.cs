using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using LauncherVI.Engine;

// 启动器侧「分构建 + 下载 + 卸载」的契约检查：
//   1. repos.json 的 builds[] 解析（含旧版单 executable 回落与坏条目跳过）；
//   2. 显卡匹配只按 model > architecture > vendor > 通用，未知硬件不硬猜；
//   3. 下载端点的 Range 续传、429 额度、401 授权、SHA-256 校验与复用；
//   4. 卸载：目录安全判定、着色器开关、"删不掉就不清登记"的顺序。
//
// 卸载检查要跑真实的文件操作，所以先用 LAUNCHER_VI_DATA 把数据目录指到临时区
// （必须在任何代码第一次读 LauncherPaths.DataDir 之前设置）。
string removalRoot = Path.Combine(Path.GetTempPath(), "launcher-removal-checks-" + Guid.NewGuid().ToString("N"));
string removalDataDir = Path.Combine(removalRoot, "data");
Directory.CreateDirectory(removalDataDir);
Environment.SetEnvironmentVariable("LAUNCHER_VI_DATA", removalDataDir);

int passed = 0;
int failures = 0;

void Check(bool condition, string name)
{
    if (condition) { passed += 1; return; }
    failures += 1;
    Console.Error.WriteLine($"FAIL {name}");
}

static string Sha256(byte[] data) => Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();

const string CatalogJson = """
[
  {
    "repo": "trustno1-coder/VIctory-NVIDIA",
    "gpuVendor": "Nvidia",
    "title": { "zh-CN": "VIctory-NVIDIA", "en": "VIctory-NVIDIA" },
    "description": { "zh-CN": "面向 NVIDIA 的分支", "en": "NVIDIA fork" },
    "versions": [
      {
        "name": "20261203_1",
        "builtAt": "2026-12-03T00:00:00Z",
        "builds": [
          {
            "id": "nvidia-rtx",
            "label": { "zh-CN": "NVIDIA 专用构建", "en": "NVIDIA build" },
            "gpuCompatibility": { "vendors": ["Nvidia"], "architectures": ["Ada"], "models": ["GeForce RTX 40"] },
            "requires": ["NVIDIA DLSS runtime"],
            "executable": { "assetId": "victory-nvidia-20261203_1-exe", "fileName": "victory.exe", "sizeBytes": 85, "sha256": "SHA1" }
          }
        ]
      }
    ]
  },
  {
    "repo": "ProjectLeonida/mandy",
    "gpuVendor": "Nvidia",
    "versions": [
      {
        "name": "20261202_1",
        "executable": { "assetId": "mandy-legacy", "fileName": "leonida.exe", "sizeBytes": 101 }
      }
    ]
  },
  { "repo": "broken/entry", "versions": [ { "name": "x", "builds": [ { "id": "bad" } ] } ] },
  { "repo": "not a repo", "versions": [] }
]
""";

var catalog = RepositoryCatalog.Parse(CatalogJson);

Check(catalog.Repositories.Count == 2, "catalog keeps only valid repositories");
var victory = catalog.Find("trustno1-coder/VIctory-NVIDIA");
Check(victory is not null, "catalog finds VIctory-NVIDIA");
Check(victory!.Category == "Nvidia", "catalog normalizes the vendor");
Check(victory.Versions[0].Name == "20261203_1", "version keeps the date_counter name");
Check(victory.Versions[0].Builds[0].Id == "nvidia-rtx", "build id is parsed");
Check(victory.Versions[0].Builds[0].Label("zh-CN") == "NVIDIA 专用构建", "four-language label resolves");
Check(victory.Versions[0].Builds[0].Label("ja") == "NVIDIA 专用构建", "missing locale falls back to zh-CN");
Check(victory.Versions[0].Builds[0].Requires.Contains("NVIDIA DLSS runtime"), "runtime requirement is kept");

var mandy = catalog.Find("ProjectLeonida/mandy");
Check(mandy!.Versions[0].Builds.Count == 1 && mandy.Versions[0].Builds[0].Id == "default",
    "catalog without builds[] becomes one legacy build");
Check(mandy.Versions[0].Builds[0].Asset.AssetId == "mandy-legacy", "legacy build keeps its asset id");
Check(mandy.Versions[0].Builds[0].IsUnrestricted, "legacy build carries no compatibility claim");

bool threw = false;
try { RepositoryCatalog.Parse("{ not json"); } catch (InvalidDataException) { threw = true; }
Check(threw, "invalid catalog JSON is refused");
threw = false;
try { RepositoryCatalog.Parse("{}"); } catch (InvalidDataException) { threw = true; }
Check(threw, "catalog without repos array is refused");

// ---- matching -------------------------------------------------------------
var adapters = new[]
{
    new GpuAdapter("Nvidia", "GeForce RTX 40", "Ada", "NVIDIA GeForce RTX 4090"),
    new GpuAdapter("AMD", "Radeon RX 7000", "RDNA 3", "AMD Radeon RX 7900 XTX"),
};

RepositoryBuild Build(string id, string[] vendors, string[] architectures, string[] models) => new()
{
    Id = id,
    Vendors = vendors,
    Architectures = architectures,
    Models = models,
    Asset = new RepositoryBuildAsset { AssetId = id, FileName = "x.exe", SizeBytes = 1 },
};

var nvidia = Build("nvidia-rtx", ["Nvidia"], ["Ada", "Ampere"], []);
var amd = Build("amd-rdna4", ["AMD"], ["RDNA 4"], []);
var universal = Build("universal", [], [], []);

var selected = RepositoryBuildMatcher.Select([universal, amd, nvidia], adapters);
Check(selected?.Build.Id == "nvidia-rtx", "vendor+architecture match beats universal");
Check(selected?.Score == RepositoryBuildMatch.ArchitectureMatch, "architecture match scores 2");

var exact = Build("nvidia-rtx40", ["Nvidia"], ["Ada"], ["GeForce RTX 40"]);
Check(RepositoryBuildMatcher.Select([nvidia, exact], adapters)?.Build.Id == "nvidia-rtx40",
    "exact model match wins over architecture");

Check(RepositoryBuildMatcher.Select([amd], [adapters[0]]) is null, "no compatible build returns null");
Check(RepositoryBuildMatcher.Select([nvidia, amd], []) is null, "unknown hardware never picks a restricted build");
Check(RepositoryBuildMatcher.Select([nvidia, universal], [])?.Build.Id == "universal",
    "unknown hardware may use an unrestricted build");

var amdOnly = new[] { new GpuAdapter("AMD", "Radeon RX 9070 XT", "RDNA 4", "AMD Radeon RX 9070 XT") };
Check(RepositoryBuildMatcher.Select([amd], amdOnly)?.Score == RepositoryBuildMatch.ArchitectureMatch,
    "AMD RDNA 4 machine selects the RDNA 4 build");

// ---- GPU classification ---------------------------------------------------
var classified = LauncherGpuInventory.Classify("NVIDIA GeForce RTX 4090");
Check(classified.Vendor == "Nvidia" && classified.Model == "GeForce RTX 40" && classified.Architecture == "Ada",
    "RTX 40 classifies as Ada");
var rtx50 = LauncherGpuInventory.Classify("NVIDIA GeForce RTX 5070 Ti");
Check(rtx50.Architecture == "Blackwell", "RTX 50 classifies as Blackwell");
var rx9070 = LauncherGpuInventory.Classify("AMD Radeon RX 9070 XT");
Check(rx9070.Vendor == "AMD" && rx9070.Architecture == "RDNA 4" && rx9070.Model.Contains("9070"),
    "RX 9070 classifies as RDNA 4");
var arc = LauncherGpuInventory.Classify("Intel(R) Arc(TM) A770 Graphics");
Check(arc.Vendor == "Intel" && arc.Architecture == "Alchemist", "Arc A770 classifies as Alchemist");
var virtualAdapter = LauncherGpuInventory.Classify("Parsec Virtual Display Adapter");
Check(virtualAdapter.Vendor.Length == 0, "virtual adapters are ignored");
Check(LauncherGpuInventory.Classify("NVIDIA GeForce RTX 3080").Architecture == "Ampere", "RTX 30 classifies as Ampere");

// ---- quota payload --------------------------------------------------------
var quota = RepositoryQuota.Parse("""{"quota":{"scope":"guest","limitBytes":52428800,"remainingBytes":1234,"resetAt":"2026-12-03T07:00:00Z"}}""");
Check(quota is not null && quota.Scope == "guest" && quota.LimitBytes == 52428800 && quota.RemainingBytes == 1234,
    "quota payload parses");
Check(RepositoryQuota.Parse("""{"assets":[]}""") is null, "payload without a quota is not mistaken for one");

// ---- downloader against a local endpoint ----------------------------------
byte[] payload = Encoding.ASCII.GetBytes(string.Concat(Enumerable.Repeat("vi-all-in-one-launcher-", 200)));
string payloadSha = Sha256(payload);
string root = Path.Combine(Path.GetTempPath(), "launcher-repo-checks-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);

await using var server = new TestEndpoint(request =>
{
    string path = request.Path;
    if (path.EndsWith("/api/launcher/quota"))
        return TestResponse.Json("""{"quota":{"scope":"guest","limitBytes":52428800,"remainingBytes":52428000,"resetAt":""}}""");
    if (path.Contains("quota-429"))
        return TestResponse.TooManyRequests();
    if (path.Contains("denied-401"))
        return TestResponse.Refused(401);
    if (path.Contains("tampered"))
        return TestResponse.Bytes(200, "application/octet-stream", payload.Select(b => (byte)(b ^ 0xFF)).ToArray());
    if (path.Contains("catalog"))
        return TestResponse.Json(CatalogJson.Replace("\"SHA1\"", $"\"{payloadSha}\""));

    long start = request.RangeStart ?? 0;
    if (start > 0)
        return TestResponse.Bytes(206, "application/octet-stream", payload[(int)start..],
            ("Content-Range", $"bytes {start}-{payload.Length - 1}/{payload.Length}"));
    return TestResponse.Bytes(200, "application/octet-stream", payload);
});

var downloader = new RepositoryDownloader(new HttpClient(), server.BaseUrl, server.BaseUrl + "/catalog");
RepositoryBuildAsset Asset(string id) => new()
{
    AssetId = id,
    FileName = "victory.exe",
    SizeBytes = payload.Length,
    Sha256 = payloadSha,
};

var asset = Asset("victory-nvidia-20261203_1-exe");

string fullDir = Path.Combine(root, "full");
var full = await downloader.DownloadAsync(asset, fullDir, null, null, CancellationToken.None);
Check(File.ReadAllBytes(full.File).SequenceEqual(payload), "download writes the exact bytes");
Check(full.Bytes == payload.Length && !full.Reused, "download reports the transferred size");

var reuse = await downloader.DownloadAsync(asset, fullDir, null, null, CancellationToken.None);
Check(reuse.Reused && reuse.Bytes == payload.Length, "a verified copy is reused instead of downloaded again");

string resumeDir = Path.Combine(root, "resume");
Directory.CreateDirectory(resumeDir);
await File.WriteAllBytesAsync(Path.Combine(resumeDir, "victory.exe.part"), payload[..500]);
int before = server.RangeRequests;
var resumed = await downloader.DownloadAsync(asset, resumeDir, null, null, CancellationToken.None);
Check(server.RangeRequests == before + 1, "a partial file is resumed with a Range request");
Check(File.ReadAllBytes(resumed.File).SequenceEqual(payload), "resumed download produces the whole file");
Check(!File.Exists(Path.Combine(resumeDir, "victory.exe.part")), "the .part file is gone after a clean finish");

string quotaDir = Path.Combine(root, "quota");
threw = false;
try
{
    await downloader.DownloadAsync(Asset("quota-429"), quotaDir, null, null, CancellationToken.None);
}
catch (RepositoryQuotaException error)
{
    threw = error.RetryAfterSeconds == 30 && error.Quota?.RemainingBytes == 52428000;
}
Check(threw, "429 surfaces retry time and remaining quota");

string deniedDir = Path.Combine(root, "denied");
threw = false;
try { await downloader.DownloadAsync(Asset("denied-401"), deniedDir, "stale-token", null, CancellationToken.None); }
catch (RepositoryAuthorizationException) { threw = true; }
Check(threw, "an expired token surfaces as an authorization error");

string tamperedDir = Path.Combine(root, "tampered");
threw = false;
try { await downloader.DownloadAsync(Asset("tampered"), tamperedDir, null, null, CancellationToken.None); }
catch (InvalidDataException) { threw = true; }
Check(threw, "a hash mismatch is refused");
Check(!File.Exists(Path.Combine(tamperedDir, "victory.exe.part")), "a mismatched download is discarded");
Check(!File.Exists(Path.Combine(tamperedDir, "victory.exe")), "a mismatched download never becomes the final file");

var quotaSnapshot = await downloader.QuotaAsync(null, CancellationToken.None);
Check(quotaSnapshot?.RemainingBytes == 52428000, "quota endpoint is read through the same client");

var remoteCatalog = await downloader.FetchCatalogAsync(CancellationToken.None);
Check(remoteCatalog.Repositories.Count == 2 && remoteCatalog.Find("ProjectLeonida/mandy") is not null,
    "catalog fetch parses the served document");

Directory.Delete(root, recursive: true);

// ---- version.json 契约：解析、占位符展开、容错 ----
const string ContractJson = """
[
  {
    "repo": "TrustNo1/Darner",
    "gpuVendor": "Nvidia",
    "versions": [
      {
        "name": "20261203_1",
        "builtAt": "2026-12-03T00:00:00Z",
        "builds": [
          {
            "id": "universal",
            "executable": {
              "assetId": "darner-exe",
              "fileName": "darner.exe",
              "sizeBytes": 20221952,
              "sha256": "59ec4f75bcd2c1dd2988b60b935fb902dc4fbc608e2739e91c335b403ef76f9b",
              "entryPoint": "darner.exe"
            }
          }
        ],
        "settings": [
          { "key": "resolution", "type": "select", "default": "native", "options": ["native", "1440"], "apply": { "kind": "environment", "name": "DARNER_RESOLUTION" } },
          { "key": "rayTracing", "type": "boolean", "default": false, "apply": { "kind": "argument", "value": "-RayTracing" } },
          { "key": "shaderCacheDir", "type": "path", "default": "{cacheDir}", "apply": { "kind": "environment", "name": "DARNER_CACHE_DIR" } },
          { "type": "select", "default": "broken" }
        ],
        "launch": {
          "workingDirectory": "{installDir}",
          "executable": "{installDir}/darner.exe",
          "arguments": ["play"],
          "environment": { "DARNER_HOME": "{dataDir}" }
        },
        "shaderCache": {
          "supported": true,
          "settingKey": "shaderCacheDir",
          "environmentVariable": "DARNER_CACHE_DIR",
          "defaultPath": "{cacheDir}",
          "precompile": { "arguments": ["preload", "{gameDir}"], "workingDirectory": "{installDir}", "environment": {} }
        },
        "executable": { "assetId": "darner-exe", "fileName": "darner.exe", "sizeBytes": 20221952, "entryPoint": "darner.exe" }
      },
      {
        "name": "20260101_1",
        "builtAt": "2026-01-01T00:00:00Z",
        "builds": [
          { "id": "universal", "executable": { "assetId": "legacy-exe", "fileName": "legacy.exe", "sizeBytes": 1024 } }
        ]
      }
    ]
  }
]
""";

var contractCatalog = RepositoryCatalog.Parse(ContractJson);
var darner = contractCatalog.Find("TrustNo1/Darner");
Check(darner is not null && darner.Versions.Count == 2, "contract catalog parses both versions");
var contractVersion = darner!.Versions[0];
Check(contractVersion.Settings.Count == 3, "settings[] drops entries without a key");
Check(contractVersion.Launch.Arguments is ["play"], "launch.arguments parsed");
Check(contractVersion.ShaderCache is { Supported: true, SettingKey: "shaderCacheDir" } &&
      contractVersion.ShaderCache.Precompile is { Arguments.Count: 2 }, "shaderCache.precompile parsed");
Check(contractVersion.Executable?.EntryPoint == "darner.exe", "version-level entryPoint parsed");
Check(contractVersion.Builds[0].Asset.EntryPoint == "darner.exe", "build-level entryPoint parsed");

var contractless = darner.Versions[1];
Check(contractless.Launch.Executable.Length == 0 && !contractless.ShaderCache.Supported,
    "missing contract fields read as unsupported");

var contractContext = new VersionContractContext
{
    InstallDir = @"C:\port\Darner",
    GameDir = @"D:\Games\GTA6",
    GameExe = @"D:\Games\GTA6\game.exe",
    CacheDir = @"C:\cache\Darner",
    DataDir = @"C:\data\LauncherVI",
    UserCacheDir = @"C:\data\LauncherVI\cache",
    RepoSlug = "TrustNo1-Darner",
};

var contractLaunch = LauncherVersionContract.BuildLaunchPlan(contractVersion, contractContext, out string contractError);
Check(contractLaunch is not null, "launch contract expands (" + contractError + ")");
Check(contractLaunch!.Exe == @"C:\port\Darner\darner.exe", "launch.executable expands to install dir");
Check(contractLaunch.Workdir == @"C:\port\Darner", "workingDirectory {installDir} expands");
Check(contractLaunch.Args is ["play"], "argv keeps 'play' as a separate item");
Check(contractLaunch.Env.TryGetValue("DARNER_HOME", out string? home) && home == @"C:\data\LauncherVI",
    "environment {dataDir} expands");
Check(contractLaunch.Env.TryGetValue("DARNER_RESOLUTION", out string? resolution) && resolution == "native",
    "setting default goes to its environment variable");
Check(contractLaunch.Env.TryGetValue("DARNER_CACHE_DIR", out string? cacheVariable) && cacheVariable == @"C:\cache\Darner",
    "shader cache setting reaches its environment variable");
Check(!contractLaunch.Args.Contains("-RayTracing"), "boolean default false adds no flag");

var overriddenContext = new VersionContractContext
{
    InstallDir = contractContext.InstallDir,
    GameDir = contractContext.GameDir,
    GameExe = contractContext.GameExe,
    CacheDir = contractContext.CacheDir,
    DataDir = contractContext.DataDir,
    UserCacheDir = contractContext.UserCacheDir,
    RepoSlug = contractContext.RepoSlug,
    Overrides = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["rayTracing"] = "true",
        ["resolution"] = "1440",
    },
};
var overriddenLaunch = LauncherVersionContract.BuildLaunchPlan(contractVersion, overriddenContext, out _);
Check(overriddenLaunch!.Args.Contains("-RayTracing"), "boolean override adds the argument flag");
Check(overriddenLaunch.Env["DARNER_RESOLUTION"] == "1440", "user override wins over the default");

var contractPrecompile = LauncherVersionContract.BuildPrecompilePlan(contractVersion, contractContext, out string precompileError);
Check(contractPrecompile is not null, "precompile contract expands (" + precompileError + ")");
Check(contractPrecompile!.Exe == @"C:\port\Darner\darner.exe", "precompile uses the install-dir entry point");
Check(contractPrecompile.Args.Count == 2 && contractPrecompile.Args[1] == @"D:\Games\GTA6",
    "precompile arguments expand {gameDir}");
Check(contractPrecompile.CacheDir == @"C:\cache\Darner", "precompile cache dir comes from the setting");
Check(LauncherVersionContract.Expand("{unknownToken}", contractContext) == string.Empty,
    "unknown placeholders are cleared, never passed through");
Check(LauncherVersionContract.BuildLaunchPlan(contractless, contractContext, out _) is null,
    "contractless version yields no launch plan");

// BLAKE3：Darner 用 blake3(exe)[:16] 当"已预热"的标记名，算错就等于没写。
// 官方向量：空串与 "abc"。
Check(Convert.ToHexString(LauncherBlake3.Hash(ReadOnlySpan<byte>.Empty)).ToLowerInvariant()
      == "af1349b9f5f9a1a6a0404dea36dcc9499bcb25c9adc112b7cc9a93cae41f3262",
    "blake3 matches the empty-input vector");
Check(Convert.ToHexString(LauncherBlake3.Hash(Encoding.ASCII.GetBytes("abc"))).ToLowerInvariant()
      == "6437b3ac38465133ffb63b75273a8db548c558465d79db03fd359c6cd5bd9d85",
    "blake3 matches the abc vector");
Check(LauncherBlake3.Hash(Encoding.ASCII.GetBytes(new string('a', 1024))).Length == 32,
    "blake3 handles a full chunk");
Check(Convert.ToHexString(LauncherBlake3.Hash(Encoding.ASCII.GetBytes(new string('a', 1025)))).ToLowerInvariant()
      != Convert.ToHexString(LauncherBlake3.Hash(Encoding.ASCII.GetBytes(new string('a', 1024)))).ToLowerInvariant(),
    "blake3 crosses the chunk boundary differently");

// ---- 本地仓库卸载：目录安全判定、着色器开关、删不掉就不清登记 ----
// 卸载的顺序是"先删文件、确认删干净、再清登记"，所以这里不但验判定，也验真实删除与失败分支。
string removalGameDir = Path.Combine(removalRoot, "game");
Directory.CreateDirectory(removalGameDir);
Check(LauncherPaths.DataDir == removalDataDir, "the check data dir points at the temp area");

string installDir = Path.Combine(removalGameDir, "repo", "owner_name", "20261203_1", "universal");
string shaderDir = Path.Combine(removalDataDir, "cache", "per-port", "owner-name");
Directory.CreateDirectory(installDir);
Directory.CreateDirectory(shaderDir);
File.WriteAllText(Path.Combine(installDir, "victory.exe"), "binary");
File.WriteAllText(Path.Combine(shaderDir, "pipeline.bin"), new string('x', 128));

Check(LauncherRepositoryRemoval.SafetyRefusal("", removalDataDir, removalGameDir).Length > 0,
    "an empty folder is refused");
Check(LauncherRepositoryRemoval.SafetyRefusal(@"relative\port", removalDataDir, removalGameDir).Length > 0,
    "a relative folder is refused");
Check(LauncherRepositoryRemoval.SafetyRefusal(@"C:\", removalDataDir, removalGameDir).Length > 0,
    "a drive root is refused");
Check(LauncherRepositoryRemoval.SafetyRefusal(removalDataDir, removalDataDir, removalGameDir).Length > 0,
    "the data dir itself is refused");
Check(LauncherRepositoryRemoval.SafetyRefusal(Path.Combine(removalDataDir, "cache"), removalDataDir, removalGameDir).Length > 0,
    "a direct child of the data dir is refused");
Check(LauncherRepositoryRemoval.SafetyRefusal(shaderDir, removalDataDir, removalGameDir).Length == 0,
    "a cache folder deep inside the data dir is allowed (that is where shader caches live)");
Check(LauncherRepositoryRemoval.SafetyRefusal(removalRoot, removalDataDir, removalGameDir).Length > 0,
    "an ancestor of the data dir is refused");
Check(LauncherRepositoryRemoval.SafetyRefusal(removalGameDir, removalDataDir, removalGameDir).Length > 0,
    "the game dir itself is refused");
Check(LauncherRepositoryRemoval.SafetyRefusal(installDir, removalDataDir, removalGameDir).Length == 0,
    "an install folder under the game dir is allowed");

var keepShaders = LauncherRepositoryRemoval.Plan("owner/name", [installDir], [shaderDir],
    deleteFiles: true, deleteShaders: false, removalDataDir, removalGameDir);
Check(keepShaders.Folders.Count == 1 && keepShaders.Folders[0] == installDir,
    "the shader cache stays out of the plan when the toggle is off");

var withShaders = LauncherRepositoryRemoval.Plan("owner/name", [installDir, installDir], [shaderDir],
    deleteFiles: true, deleteShaders: true, removalDataDir, removalGameDir);
Check(withShaders.Folders.Count == 2, "install and shader folders are both planned, duplicates dropped");
Check(withShaders.Refused.Count == 0, "no valid folder is refused");

var mixedPlan = LauncherRepositoryRemoval.Plan("owner/name", [removalDataDir, installDir], [],
    deleteFiles: true, deleteShaders: false, removalDataDir, removalGameDir);
Check(mixedPlan.Folders.Count == 1 && mixedPlan.Refused.Count == 1,
    "a folder inside the data dir is refused while the safe one still goes");
Check(mixedPlan.Refused[0].Reason.Length > 0, "a refused folder carries its reason");

var unregisterPlan = LauncherRepositoryRemoval.Plan("owner/name", [installDir], [shaderDir],
    deleteFiles: false, deleteShaders: false, removalDataDir, removalGameDir);
Check(unregisterPlan.Folders.Count == 0, "removing from the list only touches no folder");

LauncherInstalledBuilds.Record(new InstalledBuild
{
    Repo = "owner/name",
    Version = "20261203_1",
    BuildId = "universal",
    Directory = installDir,
    FileName = "victory.exe",
    SizeBytes = 6,
    Sha256 = "deadbeef",
    InstalledAt = DateTime.UtcNow.ToString("o", System.Globalization.CultureInfo.InvariantCulture),
});
Check(LauncherInstalledBuilds.IsVersionInstalled("owner/name", "20261203_1"),
    "the recorded build reads as installed while the exe is there");

var outcome = LauncherRepositoryRemoval.Execute(withShaders);
Check(outcome.Ok && outcome.Leftover.Count == 0, "execute deletes every planned folder");
Check(!Directory.Exists(installDir), "the install folder is gone after execute");
Check(!Directory.Exists(shaderDir), "the shader cache is gone after execute");

LauncherRepositoryRemoval.PruneEmptyParents(installDir, Path.Combine(removalGameDir, "repo"));
Check(!Directory.Exists(Path.Combine(removalGameDir, "repo", "owner_name")),
    "empty repository folders are pruned");
Check(Directory.Exists(Path.Combine(removalGameDir, "repo")), "pruning stops at the ports root");

LauncherInstalledBuilds.Forget("owner/name", "20261203_1", "universal");
Check(LauncherInstalledBuilds.Load().All(entry => entry.Repo != "owner/name"),
    "the build record is cleared once the files are gone");

// 删不掉的时候必须报失败：调用方据此保留登记，用户还能重试。
string lockedDir = Path.Combine(removalGameDir, "repo", "locked_repo", "20261203_1");
Directory.CreateDirectory(lockedDir);
string lockedFile = Path.Combine(lockedDir, "locked.exe");
File.WriteAllText(lockedFile, "still open");
using (new FileStream(lockedFile, FileMode.Open, FileAccess.Read, FileShare.None))
{
    var lockedPlan = LauncherRepositoryRemoval.Plan("locked/repo", [lockedDir], [],
        deleteFiles: true, deleteShaders: false, removalDataDir, removalGameDir);
    var lockedOutcome = LauncherRepositoryRemoval.Execute(lockedPlan);
    Check(!lockedOutcome.Ok, "a locked install folder reports failure instead of pretending to be gone");
    Check(lockedOutcome.Leftover.Contains(lockedDir), "the still-present folder is reported as leftover");
}
Check(Directory.Exists(lockedDir), "the folder survives, so the registration can be kept for a retry");
Directory.Delete(removalRoot, recursive: true);

Console.WriteLine($"PASS: {passed} repository build checks");
if (failures > 0)
{
    Console.Error.WriteLine($"FAILED: {failures}");
    return 1;
}
return 0;

internal sealed record TestRequest(string Path, long? RangeStart);

internal sealed record TestResponse(int Status, string ContentType, byte[] Body,
    (string Name, string Value)[] Headers)
{
    internal static TestResponse Bytes(int status, string contentType, byte[] body, params (string, string)[] headers) =>
        new(status, contentType, body, headers);

    internal static TestResponse Json(string json, int status = 200) =>
        new(status, "application/json", Encoding.UTF8.GetBytes(json), []);

    internal static TestResponse TooManyRequests() => new(429, "application/json",
        Encoding.UTF8.GetBytes("""{"error":"download_quota_exceeded","quota":{"scope":"guest","limitBytes":52428800,"remainingBytes":52428000,"resetAt":"2026-12-03T07:00:00Z"},"retryAfterSeconds":30}"""),
        [("Retry-After", "30")]);

    internal static TestResponse Refused(int status) =>
        new(status, "application/json", Encoding.UTF8.GetBytes("""{"error":"test"}"""), []);
}

/// <summary>Minimal HTTP/1.1 server (no URL ACL, one request per connection).</summary>
internal sealed class TestEndpoint : IAsyncDisposable
{
    private readonly TcpListener _listener;
    private readonly Func<TestRequest, TestResponse> _handler;
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _loop;

    internal TestEndpoint(Func<TestRequest, TestResponse> handler)
    {
        _handler = handler;
        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start();
        _loop = Task.Run(LoopAsync);
    }

    internal string BaseUrl => $"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}";
    internal int RangeRequests { get; private set; }

    private async Task LoopAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await _listener.AcceptTcpClientAsync(_stop.Token); }
            catch (OperationCanceledException) { return; }
            _ = Task.Run(() => HandleAsync(client));
        }
    }

    private async Task HandleAsync(TcpClient client)
    {
        using (client)
        {
            try
            {
                NetworkStream stream = client.GetStream();
                var header = new StringBuilder();
                byte[] buffer = new byte[4096];
                while (!header.ToString().Contains("\r\n\r\n", StringComparison.Ordinal))
                {
                    int read = await stream.ReadAsync(buffer);
                    if (read <= 0) return;
                    header.Append(Encoding.ASCII.GetString(buffer, 0, read));
                }

                string text = header.ToString();
                string requestLine = text.Split("\r\n")[0];
                string path = requestLine.Split(' ').Length > 1 ? requestLine.Split(' ')[1] : "/";
                long? rangeStart = null;
                string? rangeHeader = text.Split("\r\n")
                    .FirstOrDefault(line => line.StartsWith("Range:", StringComparison.OrdinalIgnoreCase));
                if (rangeHeader is not null)
                {
                    string value = rangeHeader["Range:".Length..].Trim();
                    if (value.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase))
                    {
                        string number = value[6..].Split('-')[0];
                        if (long.TryParse(number, out long parsed))
                        {
                            rangeStart = parsed;
                            RangeRequests += 1;
                        }
                    }
                }

                TestResponse response = _handler(new TestRequest(path, rangeStart));
                var head = new StringBuilder()
                    .Append($"HTTP/1.1 {response.Status} {StatusText(response.Status)}\r\n")
                    .Append($"Content-Type: {response.ContentType}\r\n")
                    .Append($"Content-Length: {response.Body.Length}\r\n")
                    .Append("Connection: close\r\n");
                foreach ((string name, string value) in response.Headers)
                    head.Append($"{name}: {value}\r\n");
                head.Append("\r\n");
                byte[] headBytes = Encoding.ASCII.GetBytes(head.ToString());
                await stream.WriteAsync(headBytes);
                await stream.WriteAsync(response.Body);
                await stream.FlushAsync();
            }
            catch (IOException)
            {
                // Client went away; nothing to report in a check run.
            }
        }
    }

    private static string StatusText(int status) => status switch
    {
        200 => "OK",
        206 => "Partial Content",
        401 => "Unauthorized",
        429 => "Too Many Requests",
        _ => "Status",
    };

    public async ValueTask DisposeAsync()
    {
        _stop.Cancel();
        _listener.Stop();
        try { await _loop; } catch (OperationCanceledException) { }
        _stop.Dispose();
    }
}
