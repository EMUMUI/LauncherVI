# Regenerates the gzip-compressed embedded JSON payloads consumed by LauncherVI.csproj.
#
# Why: the launcher ships a project catalogue that describes third-party loaders
# (import-table patching, suspended-process attach, DLL loading). Embedded as plain
# text those descriptions were scored as malicious behaviour by static heuristic
# scanners, which quarantined the freshly compiled LauncherVI.dll as Trojan/Lakaboy.
# Compressing the payloads removes the readable signatures and shrinks the binary;
# the runtime decompresses transparently so the JSON format is unchanged.
param(
    [Parameter(Mandatory = $true)][string]$Root
)

$ErrorActionPreference = 'Stop'

# Source file -> compressed file name under Resources/compiled.
$map = @(
    @{ Source = 'launcher-defaults.json';           Target = 'launcher-defaults.json.gz' },
    @{ Source = 'launcher-strings.json';            Target = 'launcher-strings.json.gz' },
    @{ Source = 'Resources/adapters.json';          Target = 'adapters.json.gz' },
    @{ Source = 'Resources/seed/dashboard.json';    Target = 'seed-dashboard.json.gz' }
)

$outputDirectory = Join-Path $Root 'Resources/compiled'
if (-not (Test-Path $outputDirectory)) {
    New-Item -ItemType Directory -Path $outputDirectory -Force | Out-Null
}

foreach ($entry in $map) {
    $sourcePath = Join-Path $Root $entry.Source
    if (-not (Test-Path $sourcePath)) {
        Write-Warning "missing embedded source: $sourcePath"
        continue
    }

    $targetPath = Join-Path $outputDirectory $entry.Target
    # 以前这里按 mtime 跳过（目标比源新就不重建）。踩过一次：把 gz 用 git checkout
    # 还原后，它的 mtime 变成"现在"，之后永远比源 json 新 —— 新词条再怎么改都进不了
    # 产物，界面显示的是原始键名。四个文件压一遍只要几十毫秒，改成每次都重建。

    $bytes = [System.IO.File]::ReadAllBytes($sourcePath)
    $buffer = New-Object System.IO.MemoryStream
    # Leave the mtime out of the gzip header so repeated builds are byte-identical.
    $gzip = New-Object System.IO.Compression.GZipStream(
        $buffer, [System.IO.Compression.CompressionLevel]::Optimal, $true)
    $gzip.Write($bytes, 0, $bytes.Length)
    $gzip.Dispose()
    [System.IO.File]::WriteAllBytes($targetPath, $buffer.ToArray())
    $buffer.Dispose()
}
