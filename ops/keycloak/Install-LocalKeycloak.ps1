[CmdletBinding()]
param(
    [ValidatePattern('^\d+\.\d+\.\d+$')]
    [string]$Version = '26.7.0'
)

$ErrorActionPreference = 'Stop'
$projectRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$localRoot = Join-Path $projectRoot '.local'
$installPath = Join-Path $localRoot "keycloak-$Version"

if (Test-Path (Join-Path $installPath 'bin\kc.bat')) {
    Write-Output "Keycloak $Version is already installed at $installPath"
    exit 0
}

New-Item -ItemType Directory -Path $localRoot -Force | Out-Null
$archive = Join-Path $localRoot "keycloak-$Version.zip"
$releaseMetadata = Join-Path $localRoot "keycloak-$Version-release.json"
$releaseBase = "https://github.com/keycloak/keycloak/releases/download/$Version"
$releaseApi = "https://api.github.com/repos/keycloak/keycloak/releases/tags/$Version"

if (-not (Test-Path $archive)) {
    & curl.exe -L --fail --retry 3 --connect-timeout 20 `
        -o $archive "$releaseBase/keycloak-$Version.zip"
    if ($LASTEXITCODE -ne 0) {
        throw "Keycloak archive download failed with exit code $LASTEXITCODE."
    }
}

& curl.exe -L --fail --retry 3 --connect-timeout 20 -o $releaseMetadata $releaseApi
if ($LASTEXITCODE -ne 0) {
    throw "Keycloak release metadata download failed with exit code $LASTEXITCODE."
}

$release = Get-Content $releaseMetadata -Raw | ConvertFrom-Json
$asset = $release.assets | Where-Object name -eq "keycloak-$Version.zip" | Select-Object -First 1
if (-not $asset -or -not $asset.digest -or -not $asset.digest.StartsWith('sha256:')) {
    throw 'The official GitHub release metadata did not provide a SHA-256 archive digest.'
}
$expected = $asset.digest.Substring('sha256:'.Length).ToLowerInvariant()
$actual = (Get-FileHash -Path $archive -Algorithm SHA256).Hash.ToLowerInvariant()
if ($actual -ne $expected) {
    throw "Keycloak archive checksum mismatch. Expected $expected, received $actual."
}

Expand-Archive -Path $archive -DestinationPath $localRoot -Force
Remove-Item -LiteralPath $archive, $releaseMetadata -Force
Write-Output "Installed Keycloak $Version at $installPath"
