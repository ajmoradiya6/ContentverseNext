[CmdletBinding()]
param(
    [switch]$Restart,
    [string[]]$AllowedHosts = @()
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'Import-LocalCredentialEncryption.ps1')
$projectRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$localDirectory = Join-Path $projectRoot '.local'
$secretsPath = Join-Path $localDirectory 'storage-dev-secrets.json'
$stdoutPath = Join-Path $localDirectory 'integration-worker.stdout.log'
$stderrPath = Join-Path $localDirectory 'integration-worker.stderr.log'
$pidPath = Join-Path $localDirectory 'integration-worker.pid'

New-Item -ItemType Directory -Path $localDirectory -Force | Out-Null
if (Test-Path $pidPath) {
    $existingPid = [int](Get-Content $pidPath)
    $existing = Get-Process -Id $existingPid -ErrorAction SilentlyContinue
    if ($existing -and -not $Restart) {
        throw "Integration worker is already running with PID $existingPid. Use -Restart to replace it."
    }
    if ($existing) { Stop-Process -Id $existingPid -Force }
}
if (-not (Test-Path $secretsPath)) {
    throw 'Local storage secrets are missing. Start the local API once before starting the integration worker.'
}

$secrets = Get-Content -Raw $secretsPath | ConvertFrom-Json
$env:DOTNET_ENVIRONMENT = 'Development'
$env:Storage__Enabled = 'true'
$env:Storage__Provider = 'Filesystem'
$env:Storage__RootPath = (Join-Path $projectRoot 'data\objects')
$env:Storage__CurrentKeyId = $secrets.keyId
Set-Item -Path "Env:Storage__EncryptionKeys__$($secrets.keyId)" -Value $secrets.encryptionKey
for ($index = 0; $index -lt $AllowedHosts.Count; $index++) {
    Set-Item -Path "Env:CloudImportWorker__AllowedHosts__$index" -Value $AllowedHosts[$index]
}

$process = Start-Process -FilePath 'dotnet' `
    -ArgumentList @('run', '--no-restore', '--project', '.\src\Contentverse.Worker.Integration', '--no-launch-profile') `
    -WorkingDirectory $projectRoot `
    -WindowStyle Hidden `
    -RedirectStandardOutput $stdoutPath `
    -RedirectStandardError $stderrPath `
    -PassThru

$process.Id | Set-Content -Path $pidPath
Write-Output "Contentverse integration worker is starting with PID $($process.Id)."
if ($AllowedHosts.Count -eq 0) {
    Write-Warning 'No Cloud Import hosts are allow-listed. Add -AllowedHosts when enabling a schedule.'
}
