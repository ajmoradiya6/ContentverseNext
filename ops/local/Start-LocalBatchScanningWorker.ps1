[CmdletBinding()]
param(
    [switch]$Restart,
    [string]$TesseractPath,
    [string]$PdfRasterizerPath,
    [string]$OcrLanguage = 'eng',
    [switch]$EnableQwen = $true,
    [string]$QwenEndpoint = 'http://127.0.0.1:8000',
    [string]$EmbeddingEndpoint = 'http://127.0.0.1:8001'
)

$ErrorActionPreference = 'Stop'
$projectRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$localDirectory = Join-Path $projectRoot '.local'
$secretsPath = Join-Path $localDirectory 'storage-dev-secrets.json'
$qwenSecretsPath = Join-Path $localDirectory 'qwen-dev-secrets.json'
$stdoutPath = Join-Path $localDirectory 'batch-scanning-worker.stdout.log'
$stderrPath = Join-Path $localDirectory 'batch-scanning-worker.stderr.log'
$pidPath = Join-Path $localDirectory 'batch-scanning-worker.pid'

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
    try {
        $embeddingModels = Invoke-RestMethod -Method Get -Uri "$($EmbeddingEndpoint.TrimEnd('/'))/v1/models" `
            -Headers @{ Authorization = "Bearer $($qwenSecrets.apiKey)" } -TimeoutSec 10
    }
    catch { throw "Local Qwen embeddings are not ready at '$EmbeddingEndpoint'. Start .\ops\local\Start-LocalQwenEmbeddings.ps1 first. $($_.Exception.Message)" }
    if (-not ($embeddingModels.data | Where-Object { $_.id -eq 'Qwen/Qwen3-Embedding-0.6B' })) {
        throw 'The local embedding endpoint is reachable but the required model alias is unavailable.'
    }
}

New-Item -ItemType Directory -Path $localDirectory -Force | Out-Null
if (Test-Path $pidPath) {
    $existingPid = [int](Get-Content $pidPath)
    $existing = Get-Process -Id $existingPid -ErrorAction SilentlyContinue
    if ($existing -and -not $Restart) {
        throw "Batch scanning worker is already running with PID $existingPid. Use -Restart to replace it."
    }
    if ($existing) { Stop-Process -Id $existingPid -Force }
}

Get-Process -Name 'Contentverse.Worker.BatchScanning' -ErrorAction SilentlyContinue |
    ForEach-Object { Stop-Process -Id $_.Id -Force -ErrorAction SilentlyContinue }

if (-not (Test-Path $secretsPath)) {
    throw 'Local storage secrets are missing. Start the local API once before starting the batch scanning worker.'
}

$secrets = Get-Content -Raw $secretsPath | ConvertFrom-Json
$env:DOTNET_ENVIRONMENT = 'Development'
$env:Storage__Enabled = 'true'
$env:Storage__Provider = 'Filesystem'
$env:Storage__RootPath = (Join-Path $projectRoot 'data\objects')
$env:Storage__CurrentKeyId = $secrets.keyId
Set-Item -Path "Env:Storage__EncryptionKeys__$($secrets.keyId)" -Value $secrets.encryptionKey

if ([string]::IsNullOrWhiteSpace($TesseractPath)) {
    $tesseractCommand = Get-Command 'tesseract' -ErrorAction SilentlyContinue
    if ($tesseractCommand) {
        $TesseractPath = $tesseractCommand.Source
    } else {
        $tesseractCandidates = @(
            (Join-Path $env:ProgramFiles 'Tesseract-OCR\tesseract.exe'),
            (Join-Path $env:LOCALAPPDATA 'Programs\Tesseract-OCR\tesseract.exe')
        )
        if (${env:ProgramFiles(x86)}) {
            $tesseractCandidates += Join-Path ${env:ProgramFiles(x86)} 'Tesseract-OCR\tesseract.exe'
        }
        $TesseractPath = $tesseractCandidates | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
    }
}
if ([string]::IsNullOrWhiteSpace($TesseractPath) -or -not (Test-Path -LiteralPath $TesseractPath)) {
    throw 'Tesseract OCR is required for local capture automation. Install it or pass -TesseractPath.'
}
if ([string]::IsNullOrWhiteSpace($OcrLanguage)) {
    throw 'An OCR language is required.'
}

if ([string]::IsNullOrWhiteSpace($PdfRasterizerPath)) {
    $pdfRasterizerCommand = Get-Command 'pdftoppm' -ErrorAction SilentlyContinue
    if ($pdfRasterizerCommand) {
        $PdfRasterizerPath = $pdfRasterizerCommand.Source
        if ([IO.Path]::GetExtension($PdfRasterizerPath) -ieq '.cmd') {
            $bundledExecutable = Join-Path (Split-Path $PdfRasterizerPath) '..\..\native\poppler\Library\bin\pdftoppm.exe'
            if (Test-Path -LiteralPath $bundledExecutable) {
                $PdfRasterizerPath = (Resolve-Path -LiteralPath $bundledExecutable).Path
            }
        }
    }
}
if ([string]::IsNullOrWhiteSpace($PdfRasterizerPath) -or -not (Test-Path -LiteralPath $PdfRasterizerPath)) {
    throw 'Poppler pdftoppm is required for PDF capture OCR. Install Poppler or pass -PdfRasterizerPath.'
}

$env:CaptureAutomation__Enabled = 'true'
$env:CaptureAutomation__TesseractPath = (Resolve-Path -LiteralPath $TesseractPath).Path
$env:CaptureAutomation__Language = $OcrLanguage.Trim()
$env:CaptureAutomation__TimeoutSeconds = '600'
$env:CapturePdfRasterization__Enabled = 'true'
$env:CapturePdfRasterization__ExecutablePath = (Resolve-Path -LiteralPath $PdfRasterizerPath).Path
$env:CapturePdfRasterization__Dpi = '300'
$env:CapturePdfRasterization__MaximumDimensionPixels = '4096'
$env:CapturePdfRasterization__MaximumPages = '500'
$env:CapturePdfRasterization__MaximumRenderedBytes = '1073741824'
$env:CapturePdfRasterization__TimeoutSeconds = '600'
$env:CaptureAI__Enabled = $EnableQwen.ToString().ToLowerInvariant()
$env:CaptureAI__Endpoint = $QwenEndpoint
$env:CaptureAI__ModelId = 'Qwen/Qwen3-VL-8B-Instruct'
$env:CaptureAI__TimeoutSeconds = '6000'
$env:CaptureAI__EmbeddingEndpoint = $EmbeddingEndpoint
$env:CaptureAI__EmbeddingModelId = 'Qwen/Qwen3-Embedding-0.6B'
$env:CaptureAI__MaximumImagesPerRequest = '3'
if ($EnableQwen) {
    $env:CaptureAI__ApiKey = $qwenSecrets.apiKey
    $env:CaptureAI__EmbeddingApiKey = $qwenSecrets.apiKey
}

# Normalize Windows' case-insensitive process environment before Start-Process.
$processPath = $env:Path
[Environment]::SetEnvironmentVariable('PATH', $null, 'Process')
[Environment]::SetEnvironmentVariable('Path', $processPath, 'Process')

$process = Start-Process -FilePath 'dotnet' `
    -ArgumentList @('run', '--no-restore', '--project', '.\src\Contentverse.Worker.BatchScanning', '--no-launch-profile') `
    -WorkingDirectory $projectRoot `
    -WindowStyle Hidden `
    -RedirectStandardOutput $stdoutPath `
    -RedirectStandardError $stderrPath `
    -PassThru

$process.Id | Set-Content -Path $pidPath
Write-Output "Contentverse batch scanning worker is starting with PID $($process.Id)."
Write-Output "Capture OCR is enabled with Tesseract at '$env:CaptureAutomation__TesseractPath' (language '$env:CaptureAutomation__Language')."
Write-Output "PDF OCR rasterization is enabled with Poppler at '$env:CapturePdfRasterization__ExecutablePath'."
Write-Output "Qwen capture AI enabled: $env:CaptureAI__Enabled (endpoint '$env:CaptureAI__Endpoint')."
