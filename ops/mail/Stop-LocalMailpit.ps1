[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$projectRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$pidFile = Join-Path $projectRoot '.local\mailpit.pid'

if (-not (Test-Path $pidFile)) {
    Write-Output 'No local Mailpit process ID file was found.'
    exit 0
}

$processId = Get-Content -LiteralPath $pidFile -Raw
$process = Get-Process -Id $processId.Trim() -ErrorAction SilentlyContinue
if ($process) {
    Stop-Process -Id $process.Id
    $process.WaitForExit(5000) | Out-Null
}
Remove-Item -LiteralPath $pidFile -Force
Write-Output 'Local Mailpit stopped.'
