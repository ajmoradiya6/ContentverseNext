[CmdletBinding()]
param([switch]$Restart)

$ErrorActionPreference = 'Stop'
$projectRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$localDirectory = Join-Path $projectRoot '.local'
$secretsPath = Join-Path $localDirectory 'storage-dev-secrets.json'
$stdoutPath = Join-Path $localDirectory 'document-worker.stdout.log'
$stderrPath = Join-Path $localDirectory 'document-worker.stderr.log'
$pidPath = Join-Path $localDirectory 'document-worker.pid'

New-Item -ItemType Directory -Path $localDirectory -Force | Out-Null
if (Test-Path $pidPath) {
    $existingPid = [int](Get-Content $pidPath)
    $existing = Get-Process -Id $existingPid -ErrorAction SilentlyContinue
    if ($existing -and -not $Restart) {
        throw "Document worker is already running with PID $existingPid. Use -Restart to replace it."
    }
    if ($existing) { Stop-Process -Id $existingPid -Force }
}
if (-not (Test-Path $secretsPath)) {
    throw 'Local storage secrets are missing. Start the local API once before starting the document worker.'
}

$secrets = Get-Content -Raw $secretsPath | ConvertFrom-Json
$env:DOTNET_ENVIRONMENT = 'Development'
$env:Storage__Enabled = 'true'
$env:Storage__Provider = 'Filesystem'
$env:Storage__RootPath = (Join-Path $projectRoot 'data\objects')
$env:Storage__CurrentKeyId = $secrets.keyId
Set-Item -Path "Env:Storage__EncryptionKeys__$($secrets.keyId)" -Value $secrets.encryptionKey
$ffmpegLink = Join-Path $env:LOCALAPPDATA 'Microsoft\WinGet\Links\ffmpeg.exe'
if (Test-Path $ffmpegLink) { $env:Thumbnails__FFmpegPath = $ffmpegLink }

$process = Start-Process -FilePath 'dotnet' `
    -ArgumentList @('run', '--project', '.\src\Contentverse.Worker.Document', '--no-launch-profile') `
    -WorkingDirectory $projectRoot `
    -WindowStyle Hidden `
    -RedirectStandardOutput $stdoutPath `
    -RedirectStandardError $stderrPath `
    -PassThru

$process.Id | Set-Content -Path $pidPath
Write-Output "Contentverse document worker is starting with PID $($process.Id)."
