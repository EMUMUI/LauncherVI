param(
    [string]$Dist = (Join-Path $PSScriptRoot '../../dist/LauncherVI-shared-updater-win-x64-20261201')
)

$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
$sdk = Join-Path $root '.build-state/dotnet-sdk/dotnet.exe'
if (-not (Test-Path -LiteralPath $sdk)) { throw "Repository-local .NET SDK not found: $sdk" }
$distPath = (Resolve-Path $Dist).Path
$env:DOTNET_CLI_HOME = Join-Path $root '.build-state/shared-updater/dotnet-home'
$env:NUGET_PACKAGES = Join-Path $root '.build-state/nuget-packages'
$env:DOTNET_SKIP_FIRST_TIME_EXPERIENCE = '1'
$env:TEMP = Join-Path $root '.build-state/shared-updater/temp'
$env:TMP = $env:TEMP
New-Item -ItemType Directory -Force -Path $env:TEMP | Out-Null

& $sdk run --project (Join-Path $PSScriptRoot 'SharedUpdaterChecks.csproj') -- $distPath
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
