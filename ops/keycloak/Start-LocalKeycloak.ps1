[CmdletBinding()]
param(
    [ValidatePattern('^\d+\.\d+\.\d+$')]
    [string]$Version = '26.7.0',

    [ValidateRange(1024, 65535)]
    [int]$Port = 8180
)

$ErrorActionPreference = 'Stop'
$projectRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$keycloakHome = Join-Path $projectRoot ".local\keycloak-$Version"
$keycloakCommand = Join-Path $keycloakHome 'bin\kc.bat'
$secretsPath = Join-Path $projectRoot '.local\keycloak-dev-secrets.json'
$realmTemplate = Join-Path $PSScriptRoot 'import\contentverse-realm.json'
$importDirectory = Join-Path $keycloakHome 'data\import'
$themeSource = Join-Path $PSScriptRoot 'themes\contentverse'
$themeDestination = Join-Path $keycloakHome 'themes\contentverse'

if (-not (Test-Path $keycloakCommand)) {
    throw "Keycloak is not installed. Run .\ops\keycloak\Install-LocalKeycloak.ps1 first."
}
if (-not (Test-Path (Join-Path $themeSource 'login\theme.properties'))) {
    throw "The Contentverse login theme is missing from $themeSource."
}

$java = Get-Command java -ErrorAction SilentlyContinue
if (-not $java) {
    throw 'Java was not found. Keycloak 26 requires a supported Java runtime.'
}
$env:JAVA_HOME = Split-Path (Split-Path $java.Source -Parent) -Parent

if (-not (Test-Path $secretsPath)) {
    $secrets = [ordered]@{
        keycloakAdminUsername = 'admin'
        keycloakAdminPassword = "Kc!$([guid]::NewGuid().ToString('N'))9a"
    }
    $secrets | ConvertTo-Json | Set-Content -Path $secretsPath -Encoding UTF8
}

$secrets = Get-Content $secretsPath -Raw | ConvertFrom-Json
$env:KC_BOOTSTRAP_ADMIN_USERNAME = $secrets.keycloakAdminUsername
$env:KC_BOOTSTRAP_ADMIN_PASSWORD = $secrets.keycloakAdminPassword

New-Item -ItemType Directory -Path $importDirectory -Force | Out-Null
Copy-Item -LiteralPath $realmTemplate -Destination (Join-Path $importDirectory 'contentverse-realm.json') -Force
New-Item -ItemType Directory -Path $themeDestination -Force | Out-Null
Copy-Item -Path (Join-Path $themeSource '*') -Destination $themeDestination -Recurse -Force

Write-Output 'Local development credentials:'
$secrets | ConvertTo-Json
Write-Output "Starting Keycloak at http://localhost:$Port"
& $keycloakCommand start-dev "--http-port=$Port" --import-realm --spi-theme-cache-themes=false --spi-theme-cache-templates=false --spi-theme-static-max-age=-1
