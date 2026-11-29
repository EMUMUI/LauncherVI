[CmdletBinding(SupportsShouldProcess)]
param(
    [string] $ExecutablePath = (Join-Path $PSScriptRoot 'LauncherVI.exe')
)

$ErrorActionPreference = 'Stop'
$schemeKey = 'HKCU:\Software\Classes\ramirinkovi'
$commandKey = Join-Path $schemeKey 'shell\open\command'
if (-not (Test-Path -LiteralPath $commandKey)) {
    Write-Output 'ramirinkovi:// is not registered for the current user.'
    return
}

$description = (Get-Item -LiteralPath $schemeKey).GetValue('')
if ($description -ne 'URL:Launcher VI Protocol') {
    throw 'The ramirinkovi scheme is not registered to Launcher VI; refusing to remove it.'
}

$expectedExecutable = [IO.Path]::GetFullPath($ExecutablePath)
$registeredCommand = (Get-Item -LiteralPath $commandKey).GetValue('')
if (-not $registeredCommand -or -not $registeredCommand.Contains(('"{0}"' -f $expectedExecutable), [StringComparison]::OrdinalIgnoreCase)) {
    throw 'The protocol is registered to a different executable; refusing to remove that registration.'
}

if (-not $PSCmdlet.ShouldProcess($schemeKey, 'Remove Launcher VI URL protocol for the current user')) {
    return
}

Remove-Item -LiteralPath $schemeKey -Recurse -Force
Write-Output 'Unregistered ramirinkovi:// for the current user.'
