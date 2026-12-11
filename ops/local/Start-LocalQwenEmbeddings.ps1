[CmdletBinding()]
param(
    [switch]$Restart,
    [string]$LlamaServerPath,
    [int]$Port = 8001,
    [int]$ContextSize = 2048,
    [int]$Threads = 8
)

$ErrorActionPreference = 'Stop'
$projectRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$localDirectory = Join-Path $projectRoot '.local'
$stdoutPath = Join-Path $localDirectory 'qwen-embeddings.stdout.log'
$stderrPath = Join-Path $localDirectory 'qwen-embeddings.stderr.log'
$pidPath = Join-Path $localDirectory 'qwen-embeddings.pid'
$secretsPath = Join-Path $localDirectory 'qwen-dev-secrets.json'
$modelRepository = 'Qwen/Qwen3-Embedding-0.6B-GGUF:Q8_0'
$modelAlias = 'Qwen/Qwen3-Embedding-0.6B'

New-Item -ItemType Directory -Path $localDirectory -Force | Out-Null
if (-not (Test-Path $secretsPath)) { throw 'Local Qwen secrets are missing. Start .\ops\local\Start-LocalQwen.ps1 first.' }
$qwenSecrets = Get-Content -Path $secretsPath -Raw | ConvertFrom-Json

if (Test-Path $pidPath) {
    $recordedProcessId = [int](Get-Content -Path $pidPath -Raw)
    $existing = Get-Process -Id $recordedProcessId -ErrorAction SilentlyContinue
    if ($existing -and -not $Restart) { throw "The embedding server is already running with PID $recordedProcessId. Use -Restart to replace it." }
    if ($existing) { Stop-Process -Id $recordedProcessId -Force; Start-Sleep -Milliseconds 500 }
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
    throw 'llama-server was not found. Install it with: winget install --id ggml.llamacpp --exact'
}
if ($Port -lt 1024 -or $Port -gt 65535) { throw 'Port must be between 1024 and 65535.' }
if ($ContextSize -lt 2048 -or $ContextSize -gt 32768) { throw 'ContextSize must be between 2,048 and 32,768.' }

$arguments = @(
    '-hf', $modelRepository,
    '--alias', $modelAlias,
    '--host', '127.0.0.1',
    '--port', $Port.ToString(),
    '--ctx-size', $ContextSize.ToString(),
    '--batch-size', '1024',
    '--ubatch-size', '1024',
    '--threads', $Threads.ToString(),
    '--parallel', '1',
    '--embeddings',
    '--pooling', 'last',
    '--api-key', $qwenSecrets.apiKey
)
$process = Start-Process -FilePath $LlamaServerPath -ArgumentList $arguments -WorkingDirectory $projectRoot `
    -WindowStyle Hidden -RedirectStandardOutput $stdoutPath -RedirectStandardError $stderrPath -PassThru
$process.Id | Set-Content -Path $pidPath
Write-Output "Qwen embedding server started with PID $($process.Id) on http://127.0.0.1:$Port."
Write-Output "Model alias: $modelAlias. The first start downloads the official Q8_0 GGUF (about 640 MB)."
Write-Output "Follow loading progress in '$stderrPath'."
