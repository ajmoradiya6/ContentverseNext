[CmdletBinding()]
param(
    [ValidatePattern('^\d+\.\d+\.\d+$')]
    [string]$Version = '1.30.5'
)

$ErrorActionPreference = 'Stop'
$projectRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$executable = Join-Path $projectRoot ".local\mailpit-$Version\mailpit.exe"
$dataFile = Join-Path $projectRoot '.local\mailpit.db'
$logFile = Join-Path $projectRoot '.local\mailpit.log'
$pidFile = Join-Path $projectRoot '.local\mailpit.pid'

if (-not (Test-Path $executable)) {
    throw "Mailpit is not installed. Run .\ops\mail\Install-LocalMailpit.ps1 first."
}

$existingHttp = Get-NetTCPConnection -LocalPort 8025 -State Listen -ErrorAction SilentlyContinue |
    Select-Object -First 1
$existingSmtp = Get-NetTCPConnection -LocalPort 1025 -State Listen -ErrorAction SilentlyContinue |
    Select-Object -First 1
if ($existingHttp -and $existingSmtp) {
    Write-Output 'Mailpit or another service is already listening at http://localhost:8025'
    exit 0
}
if ($existingHttp -or $existingSmtp) {
    throw 'Mailpit cannot start because only one of ports 8025 and 1025 is available.'
}

$arguments = @(
    '--smtp', '127.0.0.1:1025',
    '--listen', '127.0.0.1:8025',
    "--database=`"$dataFile`"",
    "--log-file=`"$logFile`"",
    '--disable-version-check'
)
$process = Start-Process `
    -FilePath $executable `
    -ArgumentList $arguments `
    -WindowStyle Hidden `
    -PassThru
$process.Id | Set-Content -LiteralPath $pidFile -Encoding ASCII

$deadline = [DateTime]::UtcNow.AddSeconds(15)
do {
    Start-Sleep -Milliseconds 250
    $httpListening = Get-NetTCPConnection `
        -LocalPort 8025 `
        -State Listen `
        -ErrorAction SilentlyContinue
    $smtpListening = Get-NetTCPConnection `
        -LocalPort 1025 `
        -State Listen `
        -ErrorAction SilentlyContinue
    $process.Refresh()
    if ($process.HasExited) {
        $details = if (Test-Path $logFile) {
            Get-Content -LiteralPath $logFile -Raw
        } else {
            'No Mailpit log was created.'
        }
        throw "Mailpit exited during startup. $details"
    }
} until (($httpListening -and $smtpListening) -or [DateTime]::UtcNow -ge $deadline)

if (-not $httpListening -or -not $smtpListening) {
    throw 'Mailpit did not start within 15 seconds.'
}

Write-Output "Mailpit started with process ID $($process.Id)."
Write-Output 'Inbox: http://localhost:8025'
Write-Output 'SMTP: 127.0.0.1:1025'
