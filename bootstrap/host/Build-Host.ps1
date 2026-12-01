[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$OutputFile,
    [Parameter(Mandatory = $true)][string]$OriginalHost,
    [Parameter(Mandatory = $true)][string]$RepoRoot
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$root = (Get-Item -LiteralPath $RepoRoot).FullName
$source = Join-Path $root 'bootstrap/host'
$original = Get-Item -LiteralPath $OriginalHost
$output = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputFile)
if ($original.PSIsContainer -or $original.Extension -ine '.exe' -or [IO.Path]::GetExtension($output) -ine '.exe') {
    throw 'OriginalHost and OutputFile must be paths to .exe files.'
}
if (Test-Path -LiteralPath $output) {
    throw 'OutputFile must be a new path. Build to a separate staging .exe, then replace the published apphost from the caller.'
}

if ($env:LAUNCHER_MINGW_BIN) {
    $candidate = Join-Path $env:LAUNCHER_MINGW_BIN 'g++.exe'
    if (-not (Test-Path -LiteralPath $candidate -PathType Leaf)) {
        throw 'LAUNCHER_MINGW_BIN must point to the Windows x64 MinGW bin directory containing g++.exe.'
    }
    $compiler = (Get-Item -LiteralPath $candidate).FullName
} else {
    $onPath = Get-Command g++.exe -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($onPath) { $compiler = $onPath.Source }
    else { throw 'Windows x64 MinGW g++.exe was not found. Add its bin directory to PATH or set LAUNCHER_MINGW_BIN.' }
}

$parent = [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($output)).FullName
$stage = [IO.Path]::Combine($parent, '.launcher-native-' + [Guid]::NewGuid().ToString('N'))
$null = [IO.Directory]::CreateDirectory($stage)
$oldTemp = $env:TEMP
$oldTmp = $env:TMP
$oldTmpdir = $env:TMPDIR

function Invoke-NativeBuildTool($Executable, [string[]]$Arguments) {
    & $Executable @Arguments
    if ($LASTEXITCODE -ne 0) { throw "$Executable exited with code $LASTEXITCODE." }
}

try {
    $env:TEMP = $env:TMP = $env:TMPDIR = $stage
    $target = & $compiler -dumpmachine
    if ($LASTEXITCODE -ne 0 -or $target -ne 'x86_64-w64-mingw32') {
        throw "Expected Windows x64 MinGW, got '$target'."
    }
    $hostExe = Join-Path $stage 'native-host.exe'
    $resourceExe = Join-Path $stage 'copy-resources.exe'
    $flags = @('-std=c++17', '-Os', '-s', '-Wall', '-Wextra', '-Werror', '-municode', '-static',
               '-finput-charset=UTF-8', '-Wl,--dynamicbase,--nxcompat,--high-entropy-va')
    Invoke-NativeBuildTool $compiler ($flags + @('-mwindows', (Join-Path $source 'launcher-host.cpp'), '-o', $hostExe))
    Invoke-NativeBuildTool $compiler ($flags + @((Join-Path $source 'copy-resources.cpp'), '-o', $resourceExe))
    Invoke-NativeBuildTool $resourceExe @($original.FullName, $hostExe)
    $expectedVersion = [Diagnostics.FileVersionInfo]::GetVersionInfo($original.FullName).FileVersion
    if (!$expectedVersion -or [Diagnostics.FileVersionInfo]::GetVersionInfo($hostExe).FileVersion -cne $expectedVersion) {
        throw 'The staged native host does not match OriginalHost FileVersion.'
    }
    # File.Move refuses to overwrite even if another process created the destination in the meantime.
    [IO.File]::Move($hostExe, $output)
    Get-Item -LiteralPath $output
} finally {
    $env:TEMP = $oldTemp
    $env:TMP = $oldTmp
    $env:TMPDIR = $oldTmpdir
    # Only the unique directory we just created next to the requested output is removed.
    $expected = [IO.Path]::Combine($parent, [IO.Path]::GetFileName($stage))
    $actual = Get-Item -LiteralPath $stage -ErrorAction SilentlyContinue
    if ($actual -and $actual.FullName -eq $expected -and
        $actual.Name -match '^\.launcher-native-[0-9a-f]{32}$' -and
        ($actual.Attributes -band [IO.FileAttributes]::ReparsePoint) -eq 0) {
        Remove-Item -LiteralPath $stage -Recurse -Force
    }
}
