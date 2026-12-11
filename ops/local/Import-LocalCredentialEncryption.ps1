[CmdletBinding()]
param([switch]$Initialize)

if (-not $Initialize -and -not [string]::IsNullOrWhiteSpace($env:CredentialEncryption__ActiveKeyId)) { return }

# Development only: Windows DPAPI protects the persisted key for this Windows account.
# Production deployments must inject their own backed-up, shared key ring.
$credentialDirectory = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'ContentverseNext'
$credentialKeyPath = Join-Path $credentialDirectory 'credential-encryption-key.clixml'
if (-not (Test-Path -LiteralPath $credentialKeyPath)) {
    if (-not $Initialize) { return }
    New-Item -ItemType Directory -Path $credentialDirectory -Force | Out-Null
    $credentialBytes = New-Object byte[] 32
    $credentialGenerator = [Security.Cryptography.RandomNumberGenerator]::Create()
    try {
        $credentialGenerator.GetBytes($credentialBytes)
        $credentialSecure = ConvertTo-SecureString ([Convert]::ToBase64String($credentialBytes)) -AsPlainText -Force
        $credentialSecure | Export-Clixml -LiteralPath $credentialKeyPath -NoClobber
    } finally { $credentialGenerator.Dispose(); [Array]::Clear($credentialBytes, 0, $credentialBytes.Length) }
}
$credentialStored = Import-Clixml -LiteralPath $credentialKeyPath
if ($credentialStored -isnot [Security.SecureString]) { throw 'Protected local credential key is invalid.' }
$env:CredentialEncryption__ActiveKeyId = 'local-v1'
${env:CredentialEncryption__Keys__local-v1} = ([Net.NetworkCredential]::new('', $credentialStored)).Password
$credentialStored.Dispose()
