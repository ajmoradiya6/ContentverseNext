[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [ValidateLength(1, 200)]
    [string]$TenantId,

    [Parameter(Mandatory = $true, ParameterSetName = 'StaticToken')]
    [ValidateNotNullOrEmpty()]
    [string]$AccessToken,

    [Parameter(Mandatory = $true, ParameterSetName = 'OAuth')]
    [ValidateNotNullOrEmpty()]
    [string]$TokenEndpoint,

    [Parameter(Mandatory = $true, ParameterSetName = 'OAuth')]
    [ValidateLength(1, 200)]
    [string]$ClientId,

    [Parameter(Mandatory = $true, ParameterSetName = 'OAuth')]
    [ValidateNotNullOrEmpty()]
    [string]$ClientSecret,

    [Parameter(ParameterSetName = 'OAuth')]
    [string]$Scope,

    [Parameter(Mandatory = $true, ParameterSetName = 'OAuthSecretsFile')]
    [ValidateNotNullOrEmpty()]
    [string]$OAuthSecretsPath,

    [string]$ApiBaseUri = 'http://localhost:5038',
    [string]$WorkerInstance = 'reference-sandbox-local',
    [switch]$Restart
)

$ErrorActionPreference = 'Stop'
$projectRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$localDirectory = Join-Path $projectRoot '.local'
$stdoutPath = Join-Path $localDirectory 'reference-insurance-sandbox-agent.stdout.log'
$stderrPath = Join-Path $localDirectory 'reference-insurance-sandbox-agent.stderr.log'
$pidPath = Join-Path $localDirectory 'reference-insurance-sandbox-agent.pid'
$projectPath = Join-Path $projectRoot `
    'src\Contentverse.Reference.InsuranceSandboxAgent\Contentverse.Reference.InsuranceSandboxAgent.csproj'

$parsedApiUri = $null
if (-not [Uri]::TryCreate($ApiBaseUri, [UriKind]::Absolute, [ref]$parsedApiUri) -or
    $parsedApiUri.Scheme -notin @('http', 'https')) {
    throw 'ApiBaseUri must be an absolute HTTP(S) URI.'
}
if ($WorkerInstance -notmatch '^[A-Za-z0-9][A-Za-z0-9._-]{0,63}$') {
    throw 'WorkerInstance must contain 1-64 letters, numbers, dots, underscores, or hyphens.'
}
if ($PSCmdlet.ParameterSetName -eq 'OAuthSecretsFile') {
    $resolvedSecretsPath = (Resolve-Path -LiteralPath $OAuthSecretsPath).Path
    $oauthSecrets = Get-Content -LiteralPath $resolvedSecretsPath -Raw | ConvertFrom-Json
    $TokenEndpoint = [string]$oauthSecrets.tokenEndpoint
    $ClientId = [string]$oauthSecrets.clientId
    $ClientSecret = [string]$oauthSecrets.clientSecret
    $Scope = [string]$oauthSecrets.scope
    if ([string]::IsNullOrWhiteSpace($TokenEndpoint) -or
        [string]::IsNullOrWhiteSpace($ClientId) -or
        [string]::IsNullOrWhiteSpace($ClientSecret)) {
        throw 'OAuthSecretsPath must contain tokenEndpoint, clientId, and clientSecret values.'
    }
}
if ($PSCmdlet.ParameterSetName -in @('OAuth', 'OAuthSecretsFile')) {
    $parsedTokenUri = $null
    if (-not [Uri]::TryCreate($TokenEndpoint, [UriKind]::Absolute, [ref]$parsedTokenUri) -or
        ($parsedTokenUri.Scheme -ne 'https' -and
            -not ($parsedTokenUri.Scheme -eq 'http' -and $parsedTokenUri.IsLoopback))) {
        throw 'TokenEndpoint must use HTTPS, except for loopback development.'
    }
}

New-Item -ItemType Directory -Path $localDirectory -Force | Out-Null
if (Test-Path -LiteralPath $pidPath) {
    $recordedProcessId = [int](Get-Content -LiteralPath $pidPath -Raw)
    $existing = Get-Process -Id $recordedProcessId -ErrorAction SilentlyContinue
    if ($existing -and -not $Restart) {
        throw "Reference insurance sandbox agent is already running with PID $recordedProcessId. Use -Restart to replace it."
    }
    if ($existing) {
        Stop-Process -Id $recordedProcessId -Force
        Start-Sleep -Milliseconds 500
    }
}

$previousBaseUri = $env:Contentverse__BaseUri
$previousTenantId = $env:Contentverse__TenantId
$previousAccessToken = $env:Contentverse__AccessToken
$previousTokenEndpoint = $env:Contentverse__OAuth__TokenEndpoint
$previousClientId = $env:Contentverse__OAuth__ClientId
$previousClientSecret = $env:Contentverse__OAuth__ClientSecret
$previousScope = $env:Contentverse__OAuth__Scope
$previousWorkerInstance = $env:Contentverse__WorkerInstance
try {
    $env:Contentverse__BaseUri = $ApiBaseUri
    $env:Contentverse__TenantId = $TenantId.Trim()
    if ($PSCmdlet.ParameterSetName -in @('OAuth', 'OAuthSecretsFile')) {
        $env:Contentverse__AccessToken = $null
        $env:Contentverse__OAuth__TokenEndpoint = $TokenEndpoint
        $env:Contentverse__OAuth__ClientId = $ClientId
        $env:Contentverse__OAuth__ClientSecret = $ClientSecret
        $env:Contentverse__OAuth__Scope = $Scope
    }
    else {
        $env:Contentverse__AccessToken = $AccessToken
        $env:Contentverse__OAuth__TokenEndpoint = $null
        $env:Contentverse__OAuth__ClientId = $null
        $env:Contentverse__OAuth__ClientSecret = $null
        $env:Contentverse__OAuth__Scope = $null
    }
    $env:Contentverse__WorkerInstance = $WorkerInstance
    $quotedProjectPath = '"' + $projectPath + '"'
    $process = Start-Process -FilePath 'dotnet' `
        -ArgumentList @('run', '--no-restore', '--project', $quotedProjectPath, '--no-launch-profile') `
        -WorkingDirectory $projectRoot `
        -WindowStyle Hidden `
        -RedirectStandardOutput $stdoutPath `
        -RedirectStandardError $stderrPath `
        -PassThru
}
finally {
    $env:Contentverse__BaseUri = $previousBaseUri
    $env:Contentverse__TenantId = $previousTenantId
    $env:Contentverse__AccessToken = $previousAccessToken
    $env:Contentverse__OAuth__TokenEndpoint = $previousTokenEndpoint
    $env:Contentverse__OAuth__ClientId = $previousClientId
    $env:Contentverse__OAuth__ClientSecret = $previousClientSecret
    $env:Contentverse__OAuth__Scope = $previousScope
    $env:Contentverse__WorkerInstance = $previousWorkerInstance
}

$process.Id | Set-Content -LiteralPath $pidPath
Write-Output "Reference insurance sandbox agent is starting with PID $($process.Id) for tenant '$($TenantId.Trim())'."
Write-Warning 'This agent uses synthetic insurance data only. Do not bind this provider as a production system of record.'
