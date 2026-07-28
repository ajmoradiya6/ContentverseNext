[CmdletBinding()]
param(
    [int]$Port = 5038,
    [ValidateSet('Saas', 'OnPremises')]
    [string]$DeploymentMode = 'OnPremises',
    [switch]$Restart
)

$ErrorActionPreference = 'Stop'
$projectRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$localDirectory = Join-Path $projectRoot '.local'
$secretsPath = Join-Path $localDirectory 'storage-dev-secrets.json'
$stdoutPath = Join-Path $localDirectory 'api.stdout.log'
$stderrPath = Join-Path $localDirectory 'api.stderr.log'
$pidPath = Join-Path $localDirectory 'api.pid'

New-Item -ItemType Directory -Path $localDirectory -Force | Out-Null

$listener = Get-NetTCPConnection -LocalPort $Port -State Listen -ErrorAction SilentlyContinue |
    Select-Object -First 1
if ($listener) {
    if (-not $Restart) {
        throw "Port $Port is already in use. Run this script with -Restart to replace the local API process."
    }
    Stop-Process -Id $listener.OwningProcess -Force
    Start-Sleep -Milliseconds 500
}

if (Test-Path $secretsPath) {
    $secrets = Get-Content -Raw $secretsPath | ConvertFrom-Json
}
else {
    $keyBytes = New-Object byte[] 32
    $random = [System.Security.Cryptography.RandomNumberGenerator]::Create()
    try {
        $random.GetBytes($keyBytes)
    }
    finally {
        $random.Dispose()
    }
    $secrets = [ordered]@{
        keyId = 'local-development-1'
        encryptionKey = [Convert]::ToBase64String($keyBytes)
    }
    $secrets | ConvertTo-Json | Set-Content -Path $secretsPath -Encoding UTF8
    [Array]::Clear($keyBytes, 0, $keyBytes.Length)
}

$env:ASPNETCORE_ENVIRONMENT = 'KeycloakLocal'
$env:Deployment__Mode = $DeploymentMode
$env:Storage__Enabled = 'true'
$env:Storage__Provider = 'Filesystem'
$env:Storage__RootPath = (Join-Path $projectRoot 'data\objects')
$env:Storage__CurrentKeyId = $secrets.keyId
Set-Item -Path "Env:Storage__EncryptionKeys__$($secrets.keyId)" -Value $secrets.encryptionKey

$process = Start-Process -FilePath 'dotnet' `
    -ArgumentList @(
        'run', '--project', '.\src\Contentverse.Api',
        '--no-launch-profile', '--urls', "http://localhost:$Port"
    ) `
    -WorkingDirectory $projectRoot `
    -WindowStyle Hidden `
    -RedirectStandardOutput $stdoutPath `
    -RedirectStandardError $stderrPath `
    -PassThru

$process.Id | Set-Content -Path $pidPath
Write-Output "Contentverse API is starting on http://localhost:$Port in $DeploymentMode mode with encrypted local object storage."
