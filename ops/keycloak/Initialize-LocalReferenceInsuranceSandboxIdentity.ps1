[CmdletBinding()]
param(
    [ValidateNotNullOrEmpty()]
    [string]$KeycloakBaseUri = 'http://localhost:8180',

    [ValidatePattern('^[A-Za-z0-9._-]{1,100}$')]
    [string]$Realm = 'contentverse',

    [ValidatePattern('^[A-Za-z0-9._-]{2,100}$')]
    [string]$ClientId = 'contentverse-reference-insurance-sandbox',

    [ValidatePattern('^[A-Za-z0-9._-]{2,100}$')]
    [string]$Audience = 'contentverse-api',

    [string]$CredentialsPath,

    [switch]$RotateSecret
)

$ErrorActionPreference = 'Stop'
$projectRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$adminSecretsPath = Join-Path $projectRoot '.local\keycloak-dev-secrets.json'
if ([string]::IsNullOrWhiteSpace($CredentialsPath)) {
    $CredentialsPath = Join-Path $projectRoot '.local\reference-insurance-sandbox-agent-secrets.json'
}
else {
    $CredentialsPath = [System.IO.Path]::GetFullPath($CredentialsPath)
}

$baseUri = $null
if (-not [Uri]::TryCreate($KeycloakBaseUri.TrimEnd('/'), [UriKind]::Absolute, [ref]$baseUri) -or
    $baseUri.Scheme -notin @('http', 'https') -or -not $baseUri.IsLoopback) {
    throw 'This local bootstrap accepts only a loopback HTTP(S) KeycloakBaseUri.'
}
if (-not (Test-Path -LiteralPath $adminSecretsPath)) {
    throw "Local Keycloak administrator credentials were not found at $adminSecretsPath. Start local Keycloak first."
}

$adminSecrets = Get-Content -LiteralPath $adminSecretsPath -Raw | ConvertFrom-Json
if ([string]::IsNullOrWhiteSpace($adminSecrets.keycloakAdminUsername) -or
    [string]::IsNullOrWhiteSpace($adminSecrets.keycloakAdminPassword)) {
    throw 'The local Keycloak administrator credentials file is invalid.'
}

$realmSegment = [Uri]::EscapeDataString($Realm)
$adminTokenEndpoint = "$($baseUri.AbsoluteUri.TrimEnd('/'))/realms/master/protocol/openid-connect/token"
$tokenEndpoint = "$($baseUri.AbsoluteUri.TrimEnd('/'))/realms/$realmSegment/protocol/openid-connect/token"
$adminTokenResponse = Invoke-RestMethod -Method Post -Uri $adminTokenEndpoint `
    -ContentType 'application/x-www-form-urlencoded' -Body @{
        client_id = 'admin-cli'
        grant_type = 'password'
        username = [string]$adminSecrets.keycloakAdminUsername
        password = [string]$adminSecrets.keycloakAdminPassword
    }
if ([string]::IsNullOrWhiteSpace($adminTokenResponse.access_token)) {
    throw 'Keycloak did not return an administrator access token.'
}
$adminHeaders = @{ Authorization = "Bearer $($adminTokenResponse.access_token)" }
$adminRoot = "$($baseUri.AbsoluteUri.TrimEnd('/'))/admin/realms/$realmSegment"

function Invoke-KeycloakAdminJson {
    param(
        [Parameter(Mandatory = $true)]
        [ValidateSet('Get', 'Post', 'Put')]
        [string]$Method,

        [Parameter(Mandatory = $true)]
        [string]$Path,

        [object]$Body
    )

    $parameters = @{
        Method = $Method
        Uri = "$adminRoot/$Path"
        Headers = $adminHeaders
    }
    if ($null -ne $Body) {
        $parameters.ContentType = 'application/json'
        $parameters.Body = $Body | ConvertTo-Json -Depth 20 -Compress
    }
    Invoke-RestMethod @parameters
}

function Set-JsonProperty {
    param(
        [Parameter(Mandatory = $true)]
        [psobject]$InputObject,

        [Parameter(Mandatory = $true)]
        [string]$Name,

        [AllowNull()]
        [object]$Value
    )

    if ($InputObject.PSObject.Properties.Name -contains $Name) {
        $InputObject.$Name = $Value
    }
    else {
        $InputObject | Add-Member -NotePropertyName $Name -NotePropertyValue $Value -Force
    }
}

function Save-ProtocolMapper {
    param(
        [Parameter(Mandatory = $true)]
        [string]$ClientUuid,

        [Parameter(Mandatory = $true)]
        [hashtable]$Definition
    )

    $mappers = @(Invoke-KeycloakAdminJson -Method Get `
        -Path "clients/$ClientUuid/protocol-mappers/models")
    $matches = @($mappers | Where-Object name -eq $Definition.name)
    if ($matches.Count -gt 1) {
        throw "Keycloak contains duplicate protocol mappers named '$($Definition.name)'."
    }
    if ($matches.Count -eq 0) {
        Invoke-KeycloakAdminJson -Method Post `
            -Path "clients/$ClientUuid/protocol-mappers/models" -Body $Definition | Out-Null
        return
    }
    $Definition.id = [string]$matches[0].id
    Invoke-KeycloakAdminJson -Method Put `
        -Path "clients/$ClientUuid/protocol-mappers/models/$($matches[0].id)" `
        -Body $Definition | Out-Null
}

$encodedClientId = [Uri]::EscapeDataString($ClientId)
$clients = @(Invoke-KeycloakAdminJson -Method Get -Path "clients?clientId=$encodedClientId")
if ($clients.Count -gt 1) {
    throw "Keycloak returned more than one client named '$ClientId'."
}
if ($clients.Count -eq 0) {
    $clientDefinition = [ordered]@{
        clientId = $ClientId
        name = 'Contentverse reference insurance sandbox agent'
        description = 'Local synthetic connector agent. Not a production system-of-record identity.'
        enabled = $true
        protocol = 'openid-connect'
        clientAuthenticatorType = 'client-secret'
        publicClient = $false
        bearerOnly = $false
        serviceAccountsEnabled = $true
        standardFlowEnabled = $false
        implicitFlowEnabled = $false
        directAccessGrantsEnabled = $false
    }
    Invoke-KeycloakAdminJson -Method Post -Path 'clients' -Body $clientDefinition | Out-Null
    $clients = @(Invoke-KeycloakAdminJson -Method Get -Path "clients?clientId=$encodedClientId")
}
if ($clients.Count -ne 1 -or [string]::IsNullOrWhiteSpace($clients[0].id)) {
    throw "The dedicated Keycloak client '$ClientId' could not be resolved."
}

$client = $clients[0]
Set-JsonProperty $client 'name' 'Contentverse reference insurance sandbox agent'
Set-JsonProperty $client 'description' `
    'Local synthetic connector agent. Not a production system-of-record identity.'
Set-JsonProperty $client 'enabled' $true
Set-JsonProperty $client 'protocol' 'openid-connect'
Set-JsonProperty $client 'clientAuthenticatorType' 'client-secret'
Set-JsonProperty $client 'publicClient' $false
Set-JsonProperty $client 'bearerOnly' $false
Set-JsonProperty $client 'serviceAccountsEnabled' $true
Set-JsonProperty $client 'standardFlowEnabled' $false
Set-JsonProperty $client 'implicitFlowEnabled' $false
Set-JsonProperty $client 'directAccessGrantsEnabled' $false
Invoke-KeycloakAdminJson -Method Put -Path "clients/$($client.id)" -Body $client | Out-Null

$agentEmail = "$ClientId@local.contentverse.invalid"
$commonMapperConfig = @{
    'access.token.claim' = 'true'
    'id.token.claim' = 'false'
    'userinfo.token.claim' = 'false'
    'introspection.token.claim' = 'true'
}
Save-ProtocolMapper $client.id @{
    name = 'contentverse-api-audience'
    protocol = 'openid-connect'
    protocolMapper = 'oidc-audience-mapper'
    consentRequired = $false
    config = @{
        'included.client.audience' = $Audience
        'access.token.claim' = 'true'
        'id.token.claim' = 'false'
        'userinfo.token.claim' = 'false'
        'introspection.token.claim' = 'true'
    }
}
foreach ($claim in @(
    @{ Name = 'email'; Value = $agentEmail; Type = 'String' },
    @{ Name = 'email_verified'; Value = 'true'; Type = 'boolean' },
    @{ Name = 'preferred_username'; Value = "service-account-$ClientId"; Type = 'String' },
    @{ Name = 'name'; Value = 'Reference insurance sandbox agent'; Type = 'String' }
)) {
    $config = @{} + $commonMapperConfig
    $config['claim.name'] = $claim.Name
    $config['claim.value'] = $claim.Value
    $config['jsonType.label'] = $claim.Type
    Save-ProtocolMapper $client.id @{
        name = "contentverse-agent-$($claim.Name.Replace('_', '-'))"
        protocol = 'openid-connect'
        protocolMapper = 'oidc-hardcoded-claim-mapper'
        consentRequired = $false
        config = $config
    }
}

$serviceAccount = Invoke-KeycloakAdminJson -Method Get `
    -Path "clients/$($client.id)/service-account-user"
if ([string]::IsNullOrWhiteSpace($serviceAccount.id)) {
    throw 'Keycloak did not create the dedicated service-account user.'
}
Set-JsonProperty $serviceAccount 'enabled' $true
Set-JsonProperty $serviceAccount 'email' $agentEmail
Set-JsonProperty $serviceAccount 'emailVerified' $true
Set-JsonProperty $serviceAccount 'firstName' 'Reference Insurance Sandbox'
Set-JsonProperty $serviceAccount 'lastName' 'Agent'
Set-JsonProperty $serviceAccount 'requiredActions' @()
Invoke-KeycloakAdminJson -Method Put -Path "users/$($serviceAccount.id)" `
    -Body $serviceAccount | Out-Null

$secretMethod = if ($RotateSecret) { 'Post' } else { 'Get' }
$clientSecretResponse = Invoke-KeycloakAdminJson -Method $secretMethod `
    -Path "clients/$($client.id)/client-secret"
if ([string]::IsNullOrWhiteSpace($clientSecretResponse.value)) {
    throw 'Keycloak did not return a client secret for the dedicated agent.'
}

$agentTokenResponse = Invoke-RestMethod -Method Post -Uri $tokenEndpoint `
    -ContentType 'application/x-www-form-urlencoded' -Body @{
        client_id = $ClientId
        client_secret = [string]$clientSecretResponse.value
        grant_type = 'client_credentials'
    }
if ([string]::IsNullOrWhiteSpace($agentTokenResponse.access_token)) {
    throw 'The dedicated Keycloak client did not receive an access token.'
}
$tokenSegments = $agentTokenResponse.access_token.Split('.')
if ($tokenSegments.Count -ne 3) {
    throw 'Keycloak returned an access token in an unexpected format.'
}
$payloadSegment = $tokenSegments[1].Replace('-', '+').Replace('_', '/')
$payloadSegment = $payloadSegment.PadRight(
    $payloadSegment.Length + ((4 - ($payloadSegment.Length % 4)) % 4), '=')
$tokenPayload = [Text.Encoding]::UTF8.GetString(
    [Convert]::FromBase64String($payloadSegment)) | ConvertFrom-Json
$tokenAudiences = @($tokenPayload.aud)
if ([string]::IsNullOrWhiteSpace($tokenPayload.sub) -or
    $tokenPayload.sub -ne $serviceAccount.id -or
    $tokenAudiences -notcontains $Audience -or
    [string]::IsNullOrWhiteSpace($tokenPayload.email) -or
    [string]::IsNullOrWhiteSpace($tokenPayload.preferred_username) -or
    $tokenPayload.email_verified -ne $true) {
    throw 'The dedicated service-account token is missing a required Contentverse identity claim or audience.'
}

$credentialsDirectory = Split-Path -Parent $CredentialsPath
New-Item -ItemType Directory -Path $credentialsDirectory -Force | Out-Null
$credentials = [ordered]@{
    schemaVersion = 1
    keycloakBaseUri = $baseUri.AbsoluteUri.TrimEnd('/')
    realm = $Realm
    tokenEndpoint = $tokenEndpoint
    clientId = $ClientId
    clientSecret = [string]$clientSecretResponse.value
    connectorSubject = [string]$tokenPayload.sub
    audience = $Audience
    updatedAt = [DateTimeOffset]::UtcNow.ToString('O')
}
$credentials | ConvertTo-Json | Set-Content -LiteralPath $CredentialsPath -Encoding UTF8

$adminTokenResponse = $null
$clientSecretResponse = $null
$agentTokenResponse = $null
Write-Output "Dedicated reference-insurance identity is ready for local development."
Write-Output "Client ID: $ClientId"
Write-Output "Marketplace connector subject: $($credentials.connectorSubject)"
Write-Output "Agent credentials: $CredentialsPath"
Write-Warning 'The credential file is under the ignored .local directory by default. Never commit or share it.'
