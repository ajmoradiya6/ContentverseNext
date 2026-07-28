[CmdletBinding()]
param(
    [string]$LicensePath,
    [ValidateNotNullOrEmpty()]
    [string]$Actor = 'local-development-license-import'
)

$ErrorActionPreference = 'Stop'
$projectRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
if ([string]::IsNullOrWhiteSpace($LicensePath)) {
    $LicensePath = Join-Path $projectRoot 'licenses\local-development.license.json'
}
else {
    $LicensePath = (Resolve-Path $LicensePath).Path
}

$settings = Get-Content (Join-Path $projectRoot 'src\Contentverse.Api\appsettings.json') -Raw |
    ConvertFrom-Json
$env:CONTENTVERSE_DB_CONNECTION = $settings.ConnectionStrings.Contentverse
try {
    dotnet run --project (Join-Path $projectRoot 'tools\licensing\Contentverse.LicenseImporter') -- `
        --license $LicensePath --actor $Actor
    if ($LASTEXITCODE -ne 0) {
        throw "License importer failed with exit code $LASTEXITCODE."
    }
}
finally {
    Remove-Item Env:CONTENTVERSE_DB_CONNECTION -ErrorAction SilentlyContinue
}
