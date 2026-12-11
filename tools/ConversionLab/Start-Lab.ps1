$ErrorActionPreference = 'Stop'
Set-Location -LiteralPath $PSScriptRoot
$status = $null
try { $status = Invoke-RestMethod 'http://127.0.0.1:5188/api/status' -TimeoutSec 2 } catch { }
if ($null -ne $status) {
    if ($status.app -eq 'ContentverseConversionLab') {
        Write-Host 'Conversion Lab is already running: http://127.0.0.1:5188'
        return
    }
    throw 'Port 5188 is occupied by another application.'
}
& dotnet build --nologo -v:q
if ($LASTEXITCODE -ne 0) { throw 'Build failed.' }
New-Item -ItemType Directory -Force -Path '.local' | Out-Null
$process = Start-Process -FilePath 'dotnet' -ArgumentList @('run', '--no-build', '--no-launch-profile') -WorkingDirectory $PSScriptRoot -WindowStyle Hidden -PassThru -RedirectStandardOutput '.local/server.log' -RedirectStandardError '.local/server-error.log'
$process.Id | Set-Content -LiteralPath '.local/server.pid'
for ($attempt = 0; $attempt -lt 40; $attempt++) {
    Start-Sleep -Milliseconds 500
    try {
        $status = Invoke-RestMethod 'http://127.0.0.1:5188/api/status' -TimeoutSec 1
        if ($status.app -eq 'ContentverseConversionLab') { Write-Host 'Open http://127.0.0.1:5188'; return }
    } catch { }
}
throw 'The lab did not start. Check .local/server-error.log.'
