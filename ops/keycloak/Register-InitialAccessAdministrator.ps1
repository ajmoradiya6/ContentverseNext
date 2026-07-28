[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [ValidateNotNullOrEmpty()]
    [string]$TenantId,

    [Parameter(Mandatory = $true)]
    [ValidateNotNullOrEmpty()]
    [string]$ExternalGroupId,

    [ValidateNotNullOrEmpty()]
    [string]$ProviderId = 'keycloak',

    [ValidatePattern('^[a-z0-9][a-z0-9._-]{1,99}$')]
    [string]$ProfileCode = 'tenant-administrator',

    [ValidateNotNullOrEmpty()]
    [string]$DisplayName = 'Tenant Administrator'
)

$ErrorActionPreference = 'Stop'
$projectRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$settings = Get-Content (Join-Path $projectRoot 'src\Contentverse.Api\appsettings.json') -Raw | ConvertFrom-Json
$connectionString = $settings.ConnectionStrings.Contentverse
$sqlPath = Join-Path $projectRoot 'database\bootstrap\register-initial-access-administrator.sql'
$values = @{}
foreach ($part in $connectionString.Split(';', [System.StringSplitOptions]::RemoveEmptyEntries)) {
    $pair = $part.Split('=', 2)
    if ($pair.Count -eq 2) { $values[$pair[0].Trim().ToLowerInvariant()] = $pair[1].Trim() }
}

$psql = Get-Command psql -ErrorAction SilentlyContinue
if (-not $psql) {
    $psql = Get-ChildItem 'C:\Program Files\PostgreSQL' -Recurse -Filter psql.exe -ErrorAction SilentlyContinue | Select-Object -First 1
}
if (-not $psql) { throw 'psql was not found.' }
$psqlPath = if ($psql -is [System.IO.FileInfo]) { $psql.FullName } else { $psql.Source }
$profileId = [guid]::NewGuid().ToString()
$mappingId = [guid]::NewGuid().ToString()

$env:PGPASSWORD = $values['password']
try {
    & $psqlPath -h $values['host'] -p $values['port'] -U $values['username'] -d $values['database'] `
        -v "tenant_id=$TenantId" -v "provider_id=$ProviderId" -v "external_group_id=$ExternalGroupId" `
        -v "profile_id=$profileId" -v "mapping_id=$mappingId" -v "profile_code=$ProfileCode" `
        -v "display_name=$DisplayName" -f $sqlPath
    if ($LASTEXITCODE -ne 0) { throw "Initial access administrator registration failed with exit code $LASTEXITCODE." }
}
finally {
    Remove-Item Env:PGPASSWORD -ErrorAction SilentlyContinue
}

Write-Output "Registered $ExternalGroupId as the initial administrator group for tenant $TenantId."
