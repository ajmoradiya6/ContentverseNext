[CmdletBinding()]
param(
    [switch]$Restart,
    [switch]$InitializeSecretOnly,
    [string]$LlamaServerPath,
    [int]$Port = 8000,
    [int]$ContextSize = 8192,
    [int]$Threads = 8,
    [int]$BatchThreads = 12
)

$ErrorActionPreference = 'Stop'
$projectRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$localDirectory = Join-Path $projectRoot '.local'
$stdoutPath = Join-Path $localDirectory 'qwen.stdout.log'
$stderrPath = Join-Path $localDirectory 'qwen.stderr.log'
$pidPath = Join-Path $localDirectory 'qwen.pid'
$secretsPath = Join-Path $localDirectory 'qwen-dev-secrets.json'
$modelRepository = 'Qwen/Qwen3-VL-8B-Instruct-GGUF:Q4_K_M'
$modelAlias = 'Qwen/Qwen3-VL-8B-Instruct'

New-Item -ItemType Directory -Path $localDirectory -Force | Out-Null

if (Test-Path $secretsPath) {
    $qwenSecrets = Get-Content -Path $secretsPath -Raw | ConvertFrom-Json
}
else {
    $keyBytes = New-Object byte[] 32
    $random = [System.Security.Cryptography.RandomNumberGenerator]::Create()
    try { $random.GetBytes($keyBytes) }
    finally { $random.Dispose() }
    $qwenSecrets = [ordered]@{ apiKey = [Convert]::ToBase64String($keyBytes) }
    $qwenSecrets | ConvertTo-Json | Set-Content -Path $secretsPath -Encoding UTF8
    [Array]::Clear($keyBytes, 0, $keyBytes.Length)
}
if ($InitializeSecretOnly) {
    Write-Output "Local Qwen API secret is ready at '$secretsPath'."
    return
}

if (Test-Path $pidPath) {
    $recordedProcessId = [int](Get-Content -Path $pidPath -Raw)
    $existing = Get-Process -Id $recordedProcessId -ErrorAction SilentlyContinue
    if ($existing -and -not $Restart) {
        throw "The local Qwen server is already running with PID $recordedProcessId. Use -Restart to replace it."
    }
    if ($existing) {
        Stop-Process -Id $recordedProcessId -Force
        Start-Sleep -Milliseconds 500
    }
}

$listener = Get-NetTCPConnection -LocalPort $Port -State Listen -ErrorAction SilentlyContinue | Select-Object -First 1
if ($listener) {
    if (-not $Restart) { throw "Port $Port is already in use. Use -Restart only when that listener is the local Qwen server." }
    $expectedPid = if (Test-Path $pidPath) { [int](Get-Content -Path $pidPath -Raw) } else { 0 }
    if ($listener.OwningProcess -ne $expectedPid) {
        throw "Port $Port belongs to process $($listener.OwningProcess), not the recorded local Qwen server. Stop it explicitly or choose another port."
    }
}

if ([string]::IsNullOrWhiteSpace($LlamaServerPath)) {
    $command = Get-Command 'llama-server' -ErrorAction SilentlyContinue
    if ($command) { $LlamaServerPath = $command.Source }
    else {
        $winGetPath = Join-Path $env:LOCALAPPDATA 'Microsoft\WinGet\Packages\ggml.llamacpp_Microsoft.Winget.Source_8wekyb3d8bbwe\llama-server.exe'
        if (Test-Path -LiteralPath $winGetPath) { $LlamaServerPath = $winGetPath }
    }
}
if ([string]::IsNullOrWhiteSpace($LlamaServerPath) -or -not (Test-Path -LiteralPath $LlamaServerPath)) {
    throw "llama-server was not found. Install it with: winget install --id ggml.llamacpp --exact"
}
if ($Port -lt 1024 -or $Port -gt 65535) { throw 'The Qwen port must be between 1024 and 65535.' }
if ($ContextSize -lt 4096 -or $ContextSize -gt 32768) { throw 'ContextSize must be between 4096 and 32768.' }
if ($Threads -lt 1 -or $Threads -gt 16 -or $BatchThreads -lt 1 -or $BatchThreads -gt 16) {
    throw 'Thread counts must be between 1 and 16 for this local profile.'
}

$arguments = @(
    '-hf', $modelRepository,
    '--alias', $modelAlias,
    '--host', '127.0.0.1',
    '--port', $Port.ToString(),
    '--ctx-size', $ContextSize.ToString(),
    '--threads', $Threads.ToString(),
    '--threads-batch', $BatchThreads.ToString(),
    '--parallel', '1',
    '--image-min-tokens', '1024',
    '--api-key', $qwenSecrets.apiKey
)

$process = Start-Process -FilePath $LlamaServerPath `
    -ArgumentList $arguments `
    -WorkingDirectory $projectRoot `
    -WindowStyle Hidden `
    -RedirectStandardOutput $stdoutPath `
    -RedirectStandardError $stderrPath `
    -PassThru

$process.Id | Set-Content -Path $pidPath
Write-Output "Local Qwen server started with PID $($process.Id) on http://127.0.0.1:$Port."
Write-Output "The first start downloads the Q4_K_M language model and vision projector; follow progress in '$stderrPath'."
Write-Output "Model alias: $modelAlias; context: $ContextSize; concurrency: 1."
Write-Output "API authentication is enabled with the local secret in '$secretsPath'."
