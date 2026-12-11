using System.Security.Cryptography;
using System.Text;
using Contentverse.Modules.Workflows;

namespace Contentverse.Infrastructure.PostgreSql;

internal sealed class EphemeralWorkflowCapabilityProtector : IWorkflowCapabilityProtector
{
    private readonly byte[] key = RandomNumberGenerator.GetBytes(32);

    public string Protect(string tenantId, Guid externalRequestId, string capabilityToken)
    {
        var nonce = RandomNumberGenerator.GetBytes(12);
        var plaintext = Encoding.UTF8.GetBytes(capabilityToken);
        var ciphertext = new byte[plaintext.Length];
        var tag = new byte[16];
        using var aes = new AesGcm(key, tag.Length);
        aes.Encrypt(nonce, plaintext, ciphertext, tag, Aad(tenantId, externalRequestId));
        var payload = new byte[nonce.Length + tag.Length + ciphertext.Length];
        nonce.CopyTo(payload, 0);
        tag.CopyTo(payload, nonce.Length);
        ciphertext.CopyTo(payload, nonce.Length + tag.Length);
        return Convert.ToBase64String(payload);
    }

    public string Unprotect(string tenantId, Guid externalRequestId, string protectedCapability)
    {
        var payload = Convert.FromBase64String(protectedCapability);
        if (payload.Length < 29) throw new CryptographicException("Protected capability is invalid.");
        var plaintext = new byte[payload.Length - 28];
        using var aes = new AesGcm(key, 16);
        aes.Decrypt(payload.AsSpan(0, 12), payload.AsSpan(28), payload.AsSpan(12, 16),
            plaintext, Aad(tenantId, externalRequestId));
        return Encoding.UTF8.GetString(plaintext);
    }

    private static byte[] Aad(string tenantId, Guid externalRequestId)
        => Encoding.UTF8.GetBytes($"{tenantId}\n{externalRequestId:N}");
}
