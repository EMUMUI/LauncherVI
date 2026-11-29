$ErrorActionPreference = 'Stop'
$dir = Join-Path $PSScriptRoot ('.plan-test-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory $dir | Out-Null
$updaterFakeEvents = [Collections.Generic.List[string]]::new()
$updaterFakeFailPreflight = $false
function node {
    $global:LASTEXITCODE = 0
    @{ packageFile = 'LauncherVI-1.2.3.zip'; manifestSha256 = 'a' * 64; sha256 = 'b' * 64; sizeBytes = 42 } | ConvertTo-Json -Compress
}
function ssh {
    $updaterFakeEvents.Add('ssh:' + $args[-1]); $global:LASTEXITCODE = [int]$updaterFakeFailPreflight
}
function scp {
    if ($args[-1] -notmatch '^approved-test:/srv/update-test/incoming/[a-f0-9]{32}/stable/(latest[.]json|packages/LauncherVI-1[.]2[.]3[.]zip)$') { throw 'Upload escaped the fixed allowlist.' }
    $updaterFakeEvents.Add('scp:' + $args[-1]); $global:LASTEXITCODE = 0
}
try {
    $config = Join-Path $dir 'nodes.json'
    $node = @{ sshAlias = 'approved-test'; feedRoot = '/srv/update-test'; baselineManifestSha256 = 'c' * 64; healthLatestUrl = 'https://updates.invalid/api/launcher/updates/stable/latest' }
    @{ nodes = @{ 'hong-kong' = $node; mainland = $node } } | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath $config
    $params = @{ ConfigPath=$config; Node='hong-kong'; ReleaseDirectory=$dir; PublicKeyFile='fixture-public.pem' }
    $deploy = Join-Path (Split-Path $PSScriptRoot -Parent) 'deploy.ps1'
    $null = & $deploy @params
    if ($updaterFakeEvents.Count -ne 1 -or $updaterFakeEvents[0] -notmatch 'sha256sum') { throw 'Dry run must only query the baseline.' }
    $updaterFakeEvents.Clear()
    $updaterFakeFailPreflight = $true
    try { $null = & $deploy @params -Apply; throw 'Preflight unexpectedly succeeded.' }
    catch { if ($_.Exception.Message -notlike 'SSH operation failed*') { throw } }
    if ($updaterFakeEvents.Count -ne 1) { throw 'Baseline mismatch must stop before any backup or upload.' }
    $updaterFakeEvents.Clear()
    $updaterFakeFailPreflight = $false
    $params.Node = 'mainland'
    $null = & $deploy @params -Apply
    if ($updaterFakeEvents.Count -ne 5 -or $updaterFakeEvents[1] -notmatch 'ln -s "[$]live" "backups/' -or $updaterFakeEvents[2] -notlike 'scp:*' -or $updaterFakeEvents[3] -notlike 'scp:*') { throw 'Apply must take the backup before the two uploads.' }
    if ($updaterFakeEvents[4] -notmatch 'flock -n 9' -or $updaterFakeEvents[4] -notmatch 'mv -Tf .* current' -or $updaterFakeEvents[4] -notmatch 'previous target was restored') { throw 'Activation and rollback must be in the locked SSH operation.' }
    'PASS: deployment dry run, preflight abort, backup before upload, locked activation and rollback plan (no network)'
}
finally {
    Remove-Item -LiteralPath (Join-Path $dir 'nodes.json') -ErrorAction SilentlyContinue
    Remove-Item -LiteralPath $dir
}
