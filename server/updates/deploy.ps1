#Requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$ConfigPath,
    [Parameter(Mandatory)][ValidateSet('hong-kong', 'mainland')][string]$Node,
    [Parameter(Mandatory)][string]$ReleaseDirectory,
    [Parameter(Mandatory)][string]$PublicKeyFile,
    [switch]$Apply
)

$ErrorActionPreference = 'Stop'
$target = (Get-Content -LiteralPath $ConfigPath -Raw | ConvertFrom-Json).nodes.$Node
if (-not $target -or $target.sshAlias -cnotmatch '\A[A-Za-z0-9][A-Za-z0-9_.@-]*\z') { throw 'Configure an approved SSH alias.' }
$root = [string]$target.feedRoot
if ($root -cnotmatch '\A/(?:[A-Za-z0-9_-]+/)+[A-Za-z0-9_-]+\z') { throw 'Configure a dedicated absolute update feed root.' }
$baseline = [string]$target.baselineManifestSha256
if ($baseline -cnotmatch '\A[a-f0-9]{64}\z') { throw 'Configure the verified live manifest SHA-256.' }
$url = [string]$target.healthLatestUrl
if ($url -cnotmatch '\Ahttps://[a-z0-9.-]+(?::[0-9]{1,5})?/api/launcher/updates/stable/latest\z') { throw 'Configure the approved HTTPS update URL.' }
$releaseRoot = (Resolve-Path -LiteralPath $ReleaseDirectory).Path
$candidateText = & node (Join-Path $PSScriptRoot 'verify-release.js') $releaseRoot 'stable' $PublicKeyFile
if ($LASTEXITCODE -ne 0) { throw 'Candidate verification failed; nothing was uploaded.' }
$candidate = $candidateText | ConvertFrom-Json
$id = [Guid]::NewGuid().ToString('N')
$stage = "$root/incoming/$id"
$release = "$root/releases/$id"
$package = [string]$candidate.packageFile
$manifestHash = [string]$candidate.manifestSha256
$packageHash = [string]$candidate.sha256
$packageSize = [long]$candidate.sizeBytes
$sshAlias = [string]$target.sshAlias
$sshOptions = @('-o', 'BatchMode=yes', '-o', 'StrictHostKeyChecking=yes', '-o', 'ConnectTimeout=15', '-o', 'ServerAliveInterval=10', '-o', 'ServerAliveCountMax=3')

function Invoke-Node([string]$Command) {
    $result = & ssh @sshOptions -- $sshAlias $Command
    if ($LASTEXITCODE -ne 0) { throw 'SSH operation failed. If activation was attempted, verify current and backups before retrying.' }
    return $result
}

$check = 'set -eu; cd "{0}"; test -L current; live=$(readlink -f current); case "$live" in "{0}"/releases/*) ;; *) exit 1;; esac; test "$(dirname "$live")" = "{0}/releases"; test "$(sha256sum "$live/stable/latest.json" | cut -d " " -f1)" = "{1}"' -f $root, $baseline
$null = Invoke-Node $check
if (-not $Apply) { Write-Output "Baseline and signed candidate verified for $Node. Dry run; no data uploaded."; return }

# The snapshot reference is absolute and retained before uploading any candidate data.
$null = Invoke-Node ($check + ('; mkdir -p incoming releases backups; ln -s "$live" "backups/{0}"; mkdir -m 755 "{1}" "{1}/stable" "{1}/stable/packages"' -f $id, $stage))
$uploads = @(
    @((Join-Path $releaseRoot 'stable/latest.json'), ('{0}:{1}/stable/latest.json' -f $sshAlias, $stage)),
    @((Join-Path $releaseRoot "stable/packages/$package"), ('{0}:{1}/stable/packages/{2}' -f $sshAlias, $stage, $package))
)
foreach ($upload in $uploads) {
    & scp @sshOptions -- $upload[0] $upload[1]
    if ($LASTEXITCODE -ne 0) { throw 'Staging upload failed; the active release was not changed.' }
}

# One lock spans rechecking the baseline, activation, health probes, and rollback.
$activate = @'
set -eu
cd "{0}"
exec 9>.deploy.lock
flock -n 9
test -L current
old=$(readlink -f current)
test "$old" = "$(readlink "backups/{1}")"
test "$(sha256sum "$old/stable/latest.json" | cut -d ' ' -f1)" = '{2}'
test "$(sha256sum '{3}/stable/latest.json' | cut -d ' ' -f1)" = '{4}'
test "$(sha256sum '{3}/stable/packages/{5}' | cut -d ' ' -f1)" = '{6}'
test "$(wc -c < '{3}/stable/packages/{5}' | tr -d ' ')" = '{7}'
chmod -R a-w '{3}'
mv -T '{3}' '{8}'
ln -s '{8}' '.current-{1}'
mv -Tf '.current-{1}' current
manifest=$(curl -fsS --proto '=https' --connect-timeout 5 --max-time 30 '{9}' | sha256sum | cut -d ' ' -f1) || manifest=invalid
status=$(curl -fsSI --proto '=https' --connect-timeout 5 --max-time 180 -o /dev/null -w '%{{http_code}}' '{10}') || status=000
if [ "$manifest" != '{4}' ] || [ "$status" != 200 ]; then
  test "$(readlink -f current)" = '{8}'
  ln -s "$old" '.rollback-{1}'
  mv -Tf '.rollback-{1}' current
  printf '%s\n' 'Health check failed; previous target was restored.' >&2
  exit 1
fi
'@ -f $root, $id, $baseline, $stage, $manifestHash, $package, $packageHash, $packageSize, $release, $url, ($url -replace '/latest$', "/packages/$package")
# Force LF even if this script is checked out with Windows line endings.
$null = Invoke-Node ($activate.Replace("`r", ''))
Write-Output "Activated signed release $id on $Node; retained previous target at backups/$id."
