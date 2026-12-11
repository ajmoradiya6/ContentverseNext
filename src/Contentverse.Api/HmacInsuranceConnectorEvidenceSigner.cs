using System.Security.Cryptography;
using Contentverse.Modules.Configuration;

namespace Contentverse.Api;

internal sealed class HmacInsuranceConnectorEvidenceSigner : IInsuranceConnectorEvidenceSigner
{
    private readonly byte[]? _key;
    public bool IsConfigured => _key is { Length: >= 32 };
    public string SigningKeyId { get; }

    public HmacInsuranceConnectorEvidenceSigner(string? keyId, string? base64Key)
    {
        SigningKeyId = string.IsNullOrWhiteSpace(keyId) ? "unconfigured" : keyId.Trim();
        if (string.IsNullOrWhiteSpace(base64Key)) return;
        try
        {
            var key = Convert.FromBase64String(base64Key);
            if (key.Length >= 32) _key = key;
            else CryptographicOperations.ZeroMemory(key);
        }
        catch (FormatException) { }
    }

    public InsuranceConnectorConformanceAttestation Sign(
        InsuranceConnectorConformanceEvidence evidence)
    {
        if (!IsConfigured) throw new InvalidOperationException(
            "Insurance connector conformance evidence signing is not configured.");
        var bytes = InsuranceConnectorEvidenceCodec.CanonicalBytes(evidence);
        var digest = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        var signature = Convert.ToBase64String(HMACSHA256.HashData(_key!, bytes));
        return new(evidence, digest, signature, SigningKeyId);
    }

    public bool Verify(InsuranceConnectorConformanceAttestation attestation)
    {
        if (!IsConfigured || attestation?.Evidence is null
            || string.IsNullOrWhiteSpace(attestation.EvidenceSha256)
            || string.IsNullOrWhiteSpace(attestation.Signature)
            || !string.Equals(attestation.SigningKeyId, SigningKeyId,
                StringComparison.Ordinal)) return false;
        var bytes = InsuranceConnectorEvidenceCodec.CanonicalBytes(attestation.Evidence);
        var digest = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        if (!CryptographicOperations.FixedTimeEquals(
                System.Text.Encoding.ASCII.GetBytes(digest),
                System.Text.Encoding.ASCII.GetBytes(attestation.EvidenceSha256.ToLowerInvariant())))
            return false;
        try
        {
            var supplied = Convert.FromBase64String(attestation.Signature);
            var expected = HMACSHA256.HashData(_key!, bytes);
            return CryptographicOperations.FixedTimeEquals(supplied, expected);
        }
        catch (FormatException) { return false; }
    }
}
