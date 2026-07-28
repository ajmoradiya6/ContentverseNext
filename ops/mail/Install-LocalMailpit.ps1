[CmdletBinding()]
param(
    [ValidatePattern('^\d+\.\d+\.\d+$')]
    [string]$Version = '1.30.5'
)

$ErrorActionPreference = 'Stop'
$projectRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$localRoot = Join-Path $projectRoot '.local'
$installPath = Join-Path $localRoot "mailpit-$Version"
$executable = Join-Path $installPath 'mailpit.exe'

if (Test-Path $executable) {
    Write-Output "Mailpit $Version is already installed at $installPath"
    exit 0
}

New-Item -ItemType Directory -Path $localRoot -Force | Out-Null
$archiveName = 'mailpit-windows-amd64.zip'
$archive = Join-Path $localRoot $archiveName
$releaseMetadata = Join-Path $localRoot "mailpit-$Version-release.json"
$releaseApi = "https://api.github.com/repos/axllent/mailpit/releases/tags/v$Version"

& curl.exe -L --fail --retry 3 --connect-timeout 20 -o $releaseMetadata $releaseApi
if ($LASTEXITCODE -ne 0) {
    throw "Mailpit release metadata download failed with exit code $LASTEXITCODE."
}

$release = Get-Content $releaseMetadata -Raw | ConvertFrom-Json
$asset = $release.assets | Where-Object name -eq $archiveName | Select-Object -First 1
if (-not $asset -or -not $asset.digest -or -not $asset.digest.StartsWith('sha256:')) {
    throw 'The official GitHub release metadata did not provide a SHA-256 archive digest.'
}

& curl.exe -L --fail --retry 3 --connect-timeout 20 `
    -o $archive $asset.browser_download_url
if ($LASTEXITCODE -ne 0) {
    throw "Mailpit archive download failed with exit code $LASTEXITCODE."
}

$expected = $asset.digest.Substring('sha256:'.Length).ToLowerInvariant()
$actual = (Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash.ToLowerInvariant()
if ($actual -ne $expected) {
    throw "Mailpit archive checksum mismatch. Expected $expected, received $actual."
}

New-Item -ItemType Directory -Path $installPath -Force | Out-Null
Expand-Archive -LiteralPath $archive -DestinationPath $installPath -Force
Remove-Item -LiteralPath $archive, $releaseMetadata -Force

if (-not (Test-Path $executable)) {
    throw "Mailpit was extracted but $executable was not found."
}

Write-Output "Installed Mailpit $Version at $installPath"
