param([switch]$Restart)
. (Join-Path $PSScriptRoot 'Import-LocalCredentialEncryption.ps1')

$projectRoot = Resolve-Path (Join-Path $PSScriptRoot "..\..")
$project = Join-Path $projectRoot "src\Contentverse.Worker.Workflow\Contentverse.Worker.Workflow.csproj"
$logDirectory = Join-Path $projectRoot ".runlogs"
$localDirectory = Join-Path $projectRoot ".local"
$pidPath = Join-Path $localDirectory "workflow-worker.pid"
New-Item -ItemType Directory -Path $logDirectory -Force | Out-Null
New-Item -ItemType Directory -Path $localDirectory -Force | Out-Null

if ($Restart) {
    Get-CimInstance Win32_Process | Where-Object {
        $_.Name -eq "dotnet.exe" -and $_.CommandLine -like "*Contentverse.Worker.Workflow*"
    } | ForEach-Object { Stop-Process -Id $_.ProcessId -Force }
}

$arguments = "run --project `"$project`" --no-launch-profile"
$process = Start-Process dotnet -ArgumentList $arguments -WorkingDirectory $projectRoot `
    -RedirectStandardOutput (Join-Path $logDirectory "workflow-worker.out.log") `
    -RedirectStandardError (Join-Path $logDirectory "workflow-worker.err.log") -WindowStyle Hidden -PassThru
$process.Id | Set-Content -Path $pidPath
Write-Host "Contentverse workflow worker started with launcher PID $($process.Id)."
