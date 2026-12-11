[CmdletBinding()]
param(
    [int]$Port = 5038,
    [ValidateSet('Saas', 'OnPremises')]
    [string]$DeploymentMode = 'Saas',
    [switch]$EnableQwen = $true,
    [string]$QwenEndpoint = 'http://127.0.0.1:8000',
    [switch]$Restart,
    [switch]$UseBuildOutput
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'Import-LocalCredentialEncryption.ps1')
$projectRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$localDirectory = Join-Path $projectRoot '.local'
$secretsPath = Join-Path $localDirectory 'storage-dev-secrets.json'
$qwenSecretsPath = Join-Path $localDirectory 'qwen-dev-secrets.json'
$insuranceConnectorSecretsPath = Join-Path $localDirectory 'insurance-connector-dev-secrets.json'
$stdoutPath = Join-Path $localDirectory 'api.stdout.log'
$stderrPath = Join-Path $localDirectory 'api.stderr.log'
$pidPath = Join-Path $localDirectory 'api.pid'

if ($EnableQwen) {
    if (-not (Test-Path $qwenSecretsPath)) { throw 'Local Qwen secrets are missing. Start .\ops\local\Start-LocalQwen.ps1 first.' }
    $qwenSecrets = Get-Content -Path $qwenSecretsPath -Raw | ConvertFrom-Json
    try {
        $models = Invoke-RestMethod -Method Get -Uri "$($QwenEndpoint.TrimEnd('/'))/v1/models" `
            -Headers @{ Authorization = "Bearer $($qwenSecrets.apiKey)" } -TimeoutSec 10
    }
    catch { throw "Local Qwen is not ready at '$QwenEndpoint'. Start it and wait for model loading to complete. $($_.Exception.Message)" }
    if (-not ($models.data | Where-Object { $_.id -eq 'Qwen/Qwen3-VL-8B-Instruct' })) {
        throw 'Local Qwen is reachable but the required Contentverse model alias is unavailable.'
    }
}

New-Item -ItemType Directory -Path $localDirectory -Force | Out-Null

if ($Restart -and (Test-Path $pidPath)) {
    $recordedProcessId = [int](Get-Content -Path $pidPath -Raw)
    if (Get-Process -Id $recordedProcessId -ErrorAction SilentlyContinue) {
        Stop-Process -Id $recordedProcessId -Force
        Start-Sleep -Milliseconds 500
    }
}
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

if (Test-Path $insuranceConnectorSecretsPath) {
    $insuranceConnectorSecrets = Get-Content -Raw $insuranceConnectorSecretsPath | ConvertFrom-Json
}
else {
    $signingKeyBytes = New-Object byte[] 32
    $signingRandom = [System.Security.Cryptography.RandomNumberGenerator]::Create()
    try {
        $signingRandom.GetBytes($signingKeyBytes)
    }
    finally {
        $signingRandom.Dispose()
    }
    $insuranceConnectorSecrets = [ordered]@{
        keyId = 'local-insurance-conformance-1'
        signingKey = [Convert]::ToBase64String($signingKeyBytes)
    }
    $insuranceConnectorSecrets | ConvertTo-Json | Set-Content -Path $insuranceConnectorSecretsPath -Encoding UTF8
    [Array]::Clear($signingKeyBytes, 0, $signingKeyBytes.Length)
}

$env:ASPNETCORE_ENVIRONMENT = 'KeycloakLocal'
$env:DOTNET_ENVIRONMENT = 'KeycloakLocal'
$env:Deployment__Mode = $DeploymentMode
$env:Storage__Enabled = 'true'
$env:Storage__Provider = 'Filesystem'
$env:Storage__RootPath = (Join-Path $projectRoot 'data\objects')
$env:Storage__CurrentKeyId = $secrets.keyId
Set-Item -Path "Env:Storage__EncryptionKeys__$($secrets.keyId)" -Value $secrets.encryptionKey
$env:Forms__Public__MalwareScanner__DevelopmentAllowClean = 'true'
$env:InsuranceConnectors__ConformanceSigningKeyId = $insuranceConnectorSecrets.keyId
$env:InsuranceConnectors__ConformanceSigningKey = $insuranceConnectorSecrets.signingKey
$env:CaptureAI__Enabled = $EnableQwen.ToString().ToLowerInvariant()
$env:CaptureAI__Endpoint = $QwenEndpoint
$env:CaptureAI__ModelId = 'Qwen/Qwen3-VL-8B-Instruct'
$env:CaptureAI__EmbeddingModelId = 'Qwen/Qwen3-Embedding-0.6B'
$env:CaptureAI__MaximumPagesPerRequest = '3'
$env:AssistantAI__Enabled = $EnableQwen.ToString().ToLowerInvariant()
$env:AssistantAI__Endpoint = $QwenEndpoint
$env:AssistantAI__ModelId = 'Qwen/Qwen3-VL-8B-Instruct'
if ($EnableQwen) {
    $env:CaptureAI__ApiKey = $qwenSecrets.apiKey
    $env:AssistantAI__ApiKey = $qwenSecrets.apiKey
}
$ffmpegLink = Join-Path $env:LOCALAPPDATA 'Microsoft\WinGet\Links\ffmpeg.exe'
if (Test-Path $ffmpegLink) { $env:Thumbnails__FFmpegPath = $ffmpegLink }

# Some development hosts expose both Path and PATH. Start-Process copies into a
# case-insensitive Windows environment block and rejects that duplicate pair.
$processPath = $env:Path
[Environment]::SetEnvironmentVariable('PATH', $null, 'Process')
[Environment]::SetEnvironmentVariable('Path', $processPath, 'Process')

$dotnetArguments = if ($UseBuildOutput) {
    $apiContentRoot = Join-Path $projectRoot 'src\Contentverse.Api'
    @('.\src\Contentverse.Api\bin\Debug\net9.0\Contentverse.Api.dll', '--contentRoot', ('"' + $apiContentRoot + '"'), '--urls', "http://localhost:$Port")
} else {
    @('run', '--no-restore', '--project', '.\src\Contentverse.Api', '--no-launch-profile', '--urls', "http://localhost:$Port")
}
$process = Start-Process -FilePath 'dotnet' `
    -ArgumentList $dotnetArguments `
    -WorkingDirectory $projectRoot `
    -WindowStyle Hidden `
    -RedirectStandardOutput $stdoutPath `
    -RedirectStandardError $stderrPath `
    -PassThru

$process.Id | Set-Content -Path $pidPath
Write-Output "Contentverse API is starting on http://localhost:$Port in $DeploymentMode mode with encrypted local object storage."
