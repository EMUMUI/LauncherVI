# Run after a Debug win-x64 build with a matching .NET runtime.
param(
    [string]$Bin = "$PSScriptRoot/../../bin/Debug/net8.0-windows10.0.22621.0/win-x64",
    [string]$Dotnet = (Get-Command dotnet.exe).Source
)
$ErrorActionPreference = 'Stop'
$bin = (Resolve-Path -LiteralPath $Bin).Path
$dotnet = (Resolve-Path -LiteralPath $Dotnet).Path
$root = Join-Path $env:TEMP ([guid]::NewGuid())
foreach ($mode in 'dll', 'exe') {
    $data = (New-Item -ItemType Directory -Path "$root/$mode" -Force).FullName
    $info = [Diagnostics.ProcessStartInfo]::new("$bin/LauncherVI.exe")
    if ($mode -eq 'dll') {
        $info.FileName = $dotnet
        $info.Arguments = '"' + $bin + '\LauncherVI.dll"'
    }
    $info.UseShellExecute = $false
    $info.CreateNoWindow = $true
    $info.WindowStyle = 'Hidden'
    $info.WorkingDirectory = $bin
    $info.EnvironmentVariables['DOTNET_ROOT_X64'] = Split-Path $dotnet
    foreach ($key in 'LAUNCHER_VI_DATA', 'LAUNCHER_CONNECTION_DIR', 'LAUNCHER_APPEARANCE_DIR') {
        $info.EnvironmentVariables[$key] = $data
    }
    $info.EnvironmentVariables['WEBVIEW2_USER_DATA_FOLDER'] = "$data/web"
    $info.EnvironmentVariables['LAUNCHER_VI_PROBE'] = 'repository'
    $process = [Diagnostics.Process]::Start($info)
    try {
        $stable = 0
        $timer = [Diagnostics.Stopwatch]::StartNew()
        while (!$process.HasExited -and $timer.Elapsed.TotalSeconds -lt 20) {
            Start-Sleep -Milliseconds 200
            $process.Refresh()
            if ($process.MainWindowHandle -and $process.MainWindowTitle -like 'Launcher VI*' -and $process.Responding) {
                if (++$stable -ge 10) { break }
            } else { $stable = 0 }
        }
        if ($stable -lt 10 -or !$process.CloseMainWindow() -or !$process.WaitForExit(8000) -or $process.ExitCode -ne 0) {
            throw "$mode failed to show or close its own responsive window. See $data"
        }
        if (Select-String -LiteralPath "$data/logs/launcher.log" -SimpleMatch '[crash:') {
            throw "$mode reported an unhandled exception. See $data"
        }
        Write-Output "PASS $mode responsive window, clean exit and log ($data)"
    } finally {
        if (!$process.HasExited) { $process.Kill(); [void]$process.WaitForExit(4000) }
        $process.Dispose()
    }
}
