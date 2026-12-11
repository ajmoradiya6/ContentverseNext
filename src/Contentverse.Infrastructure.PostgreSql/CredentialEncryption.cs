using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Contentverse.Infrastructure.PostgreSql;

// Keys are provisioned outside the database. Never return key material from status APIs.
public sealed class CredentialEncryption
{
    private readonly Func<string, string?> configuration;
    public CredentialEncryption() : this(key => Environment.GetEnvironmentVariable(key.Replace(":", "__"))) { }
    public CredentialEncryption(Func<string, string?> configuration) => this.configuration = configuration;
    public string? ActiveKeyId => configuration("CredentialEncryption:ActiveKeyId");
    public bool IsConfigured
    {
        get { try { var key = Key(ActiveKeyId); CryptographicOperations.ZeroMemory(key); return true; } catch (InvalidOperationException) { return false; } }
    }

    private byte[] Key(string? id)
    {
        if (string.IsNullOrWhiteSpace(id) || id.Length > 80 || !id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_'))
            throw new InvalidOperationException("Credential encryption key is not configured.");
        try
        {
            var key = Convert.FromBase64String(configuration($"CredentialEncryption:Keys:{id}") ?? "");
            if (key.Length == 32) return key;
            CryptographicOperations.ZeroMemory(key);
        }
        catch (FormatException) { }
        throw new InvalidOperationException("Credential encryption key is unavailable or invalid.");
    }

    public string Protect(string tenantId, string reference, string plaintext)
    {
        if (Encoding.UTF8.GetByteCount(plaintext) > 65536) throw new ArgumentException("Credential is too large.");
        var id = ActiveKeyId;
        var key = Key(id);
        var bytes = Encoding.UTF8.GetBytes(plaintext);
        try
        {
            var nonce = RandomNumberGenerator.GetBytes(12);
            var tag = new byte[16]; var encrypted = new byte[bytes.Length];
            using var aes = new AesGcm(key, 16);
            aes.Encrypt(nonce, bytes, encrypted, tag, Aad(tenantId, reference, id!));
            return JsonSerializer.Serialize(new Envelope(1, id!, Convert.ToBase64String(nonce), Convert.ToBase64String(tag), Convert.ToBase64String(encrypted)));
        }
        finally { CryptographicOperations.ZeroMemory(key); CryptographicOperations.ZeroMemory(bytes); }
    }

    public string Unprotect(string tenantId, string reference, string payload)
    {
        try
        {
            var envelope = JsonSerializer.Deserialize<Envelope>(payload) ?? throw new CryptographicException();
            if (envelope.Version != 1) throw new CryptographicException();
            var key = Key(envelope.KeyId);
            var ciphertext = Convert.FromBase64String(envelope.Ciphertext);
            var plain = new byte[ciphertext.Length];
            try
            {
                using var aes = new AesGcm(key, 16);
                aes.Decrypt(Convert.FromBase64String(envelope.Nonce), ciphertext, Convert.FromBase64String(envelope.Tag), plain, Aad(tenantId, reference, envelope.KeyId));
                return Encoding.UTF8.GetString(plain);
            }
            finally { CryptographicOperations.ZeroMemory(key); CryptographicOperations.ZeroMemory(plain); }
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException or JsonException or ArgumentException)
        { throw new InvalidOperationException("Stored credential could not be decrypted. Check deployment key access."); }
    }

    private static byte[] Aad(string tenant, string reference, string keyId) => JsonSerializer.SerializeToUtf8Bytes(new[] { "Contentverse.Credential.v1", tenant, reference, keyId });
    private sealed record Envelope(int Version, string KeyId, string Nonce, string Tag, string Ciphertext);
}
