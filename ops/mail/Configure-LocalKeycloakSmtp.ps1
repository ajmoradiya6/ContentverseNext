[CmdletBinding()]
param(
    [ValidatePattern('^\d+\.\d+\.\d+$')]
    [string]$KeycloakVersion = '26.7.0'
)

$ErrorActionPreference = 'Stop'
$projectRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$keycloakHome = Join-Path $projectRoot ".local\keycloak-$KeycloakVersion"
$kcadm = Join-Path $keycloakHome 'bin\kcadm.bat'
$secretsPath = Join-Path $projectRoot '.local\keycloak-dev-secrets.json'
$smtpUpdatePath = Join-Path $projectRoot '.local\keycloak-local-smtp.json'

function Test-TcpEndpoint {
    param(
        [Parameter(Mandatory)]
        [string]$HostName,
        [Parameter(Mandatory)]
        [int]$Port
    )

    $client = [System.Net.Sockets.TcpClient]::new()
    try {
        $connected = $client.ConnectAsync($HostName, $Port)
        return $connected.Wait(2000) -and $client.Connected
    } catch {
        return $false
    } finally {
        $client.Dispose()
    }
}

if (-not (Test-Path $kcadm)) {
    throw 'Keycloak is not installed.'
}
if (-not (Test-Path $secretsPath)) {
    throw 'Local Keycloak administrator credentials were not found.'
}
if (-not (Test-TcpEndpoint -HostName '127.0.0.1' -Port 1025)) {
    throw 'Mailpit is not listening on SMTP port 1025. Start Mailpit first.'
}
if (-not (Test-TcpEndpoint -HostName '127.0.0.1' -Port 8080)) {
    throw 'Keycloak is not listening on port 8080. Start Keycloak first.'
}

$java = Get-Command java -ErrorAction Stop
$env:JAVA_HOME = Split-Path (Split-Path $java.Source -Parent) -Parent
$secrets = Get-Content -LiteralPath $secretsPath -Raw | ConvertFrom-Json

& $kcadm config credentials `
    --server http://localhost:8180 `
    --realm master `
    --user $secrets.keycloakAdminUsername `
    --password $secrets.keycloakAdminPassword | Out-Null

$update = [ordered]@{
    smtpServer = [ordered]@{
        host = '127.0.0.1'
        port = '1025'
        from = 'no-reply@contentverse.local'
        fromDisplayName = 'Contentverse Next'
        ssl = 'false'
        starttls = 'false'
        auth = 'false'
    }
}

try {
    $updateJson = $update | ConvertTo-Json -Depth 4
    [System.IO.File]::WriteAllText(
        $smtpUpdatePath,
        $updateJson,
        [System.Text.UTF8Encoding]::new($false))
    & $kcadm update realms/contentverse -f $smtpUpdatePath --merge
    if ($LASTEXITCODE -ne 0) {
        throw "Keycloak SMTP configuration failed with exit code $LASTEXITCODE."
    }
} finally {
    if (Test-Path $smtpUpdatePath) {
        Remove-Item -LiteralPath $smtpUpdatePath -Force
    }
}

$realmJson = (& $kcadm get realms/contentverse) -join [Environment]::NewLine
$realm = $realmJson | ConvertFrom-Json
if ($realm.smtpServer.host -ne '127.0.0.1' -or $realm.smtpServer.port -ne '1025') {
    throw 'Keycloak did not persist the expected local SMTP configuration.'
}

Write-Output 'Keycloak now sends local verification and password-reset email to Mailpit.'
Write-Output 'Open http://localhost:8025 to read captured messages.'
