[CmdletBinding()]
param(
    [string]$ApiBaseUrl = 'http://localhost:5038',
    [string]$PreferredDeviceId,
    [switch]$SkipBuild
)

$ErrorActionPreference = 'Stop'
$projectRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$installDirectory = Join-Path $projectRoot '.local\capture-agent'
$projectPath = Join-Path $projectRoot 'src\Contentverse.Capture.Agent\Contentverse.Capture.Agent.csproj'
$agentPath = Join-Path $installDirectory 'Contentverse.Capture.Agent.exe'

New-Item -ItemType Directory -Path $installDirectory -Force | Out-Null
if (-not $SkipBuild) {
    & dotnet publish $projectPath `
        --configuration Release `
        --runtime win-x64 `
        --self-contained false `
        --output $installDirectory
    if ($LASTEXITCODE -ne 0) { throw "Capture agent publish failed with exit code $LASTEXITCODE." }
}
if (-not (Test-Path -LiteralPath $agentPath)) {
    throw "The published capture agent was not found at '$agentPath'."
}

$arguments = @('--register-protocol', '--api', $ApiBaseUrl)
if (-not [string]::IsNullOrWhiteSpace($PreferredDeviceId)) {
    $arguments += @('--device', $PreferredDeviceId)
}
& $agentPath @arguments
if ($LASTEXITCODE -ne 0) { throw "Capture agent registration failed with exit code $LASTEXITCODE." }

Write-Output "Contentverse Capture Agent installed at '$agentPath'."
Write-Output "The contentverse-capture:// protocol is registered for the current Windows user."
Write-Output 'Connected scanners:'
& $agentPath --list-scanners
