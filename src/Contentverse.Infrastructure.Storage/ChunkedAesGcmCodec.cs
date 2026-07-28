using System.Buffers;
using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace Contentverse.Infrastructure.Storage;

public sealed record EncryptionWriteResult(long PlaintextLength, long CiphertextLength, string PlaintextSha256, int ChunkSize);

public static class ChunkedAesGcmCodec
{
    private static readonly byte[] Magic = "CVOBJ001"u8.ToArray();
    private const int HeaderSize = 28;
    private const int TagSize = 16;

    public static async ValueTask<EncryptionWriteResult> EncryptAsync(
        Stream plaintext, Stream ciphertext, byte[] key, string tenantId, string objectKey, int chunkSize,
        CancellationToken cancellationToken = default)
    {
        if (!plaintext.CanRead) throw new ArgumentException("Plaintext stream must be readable.", nameof(plaintext));
        if (!ciphertext.CanWrite || !ciphertext.CanSeek) throw new ArgumentException("Ciphertext stream must be writable and seekable.", nameof(ciphertext));
        if (key.Length != 32) throw new ArgumentException("AES-256 requires a 32-byte key.", nameof(key));
        if (chunkSize is < 65536 or > 16777216) throw new ArgumentOutOfRangeException(nameof(chunkSize));

        var baseNonce = RandomNumberGenerator.GetBytes(8);
        var header = new byte[HeaderSize];
        Magic.CopyTo(header, 0);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(8, 4), chunkSize);
        BinaryPrimitives.WriteInt64LittleEndian(header.AsSpan(12, 8), 0);
        baseNonce.CopyTo(header, 20);
        await ciphertext.WriteAsync(header, cancellationToken);

        var plainBuffer = ArrayPool<byte>.Shared.Rent(chunkSize);
        var cipherBuffer = ArrayPool<byte>.Shared.Rent(chunkSize);
        var tag = new byte[TagSize];
        long totalPlaintext = 0;
        var chunkIndex = 0;
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var aes = new AesGcm(key, TagSize);

        try
        {
            while (true)
            {
                var count = await ReadChunkAsync(plaintext, plainBuffer, chunkSize, cancellationToken);
                if (count == 0) break;
                hash.AppendData(plainBuffer, 0, count);
                var nonce = CreateNonce(baseNonce, chunkIndex);
                var aad = CreateAad(tenantId, objectKey, chunkIndex);
                aes.Encrypt(nonce, plainBuffer.AsSpan(0, count), cipherBuffer.AsSpan(0, count), tag, aad);

                var lengthBytes = new byte[4];
                BinaryPrimitives.WriteInt32LittleEndian(lengthBytes, count);
                await ciphertext.WriteAsync(lengthBytes, cancellationToken);
                await ciphertext.WriteAsync(cipherBuffer.AsMemory(0, count), cancellationToken);
                await ciphertext.WriteAsync(tag, cancellationToken);
                totalPlaintext += count;
                chunkIndex++;
            }

            ciphertext.Position = 12;
            var sizeBytes = new byte[8];
            BinaryPrimitives.WriteInt64LittleEndian(sizeBytes, totalPlaintext);
            await ciphertext.WriteAsync(sizeBytes, cancellationToken);
            await ciphertext.FlushAsync(cancellationToken);
            return new EncryptionWriteResult(totalPlaintext, ciphertext.Length, Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant(), chunkSize);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plainBuffer.AsSpan(0, chunkSize));
            CryptographicOperations.ZeroMemory(cipherBuffer.AsSpan(0, chunkSize));
            ArrayPool<byte>.Shared.Return(plainBuffer);
            ArrayPool<byte>.Shared.Return(cipherBuffer);
        }
    }

    public static async ValueTask<(long Length, string Sha256)> DecryptAsync(
        Stream ciphertext, Stream plaintext, byte[] key, string tenantId, string objectKey,
        CancellationToken cancellationToken = default)
    {
        var header = new byte[HeaderSize];
        await ciphertext.ReadExactlyAsync(header, cancellationToken);
        if (!header.AsSpan(0, 8).SequenceEqual(Magic)) throw new InvalidDataException("Object encryption header is invalid.");
        var chunkSize = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(8, 4));
        var expectedLength = BinaryPrimitives.ReadInt64LittleEndian(header.AsSpan(12, 8));
        if (chunkSize is < 65536 or > 16777216 || expectedLength < 0) throw new InvalidDataException("Object encryption metadata is invalid.");
        var baseNonce = header.AsSpan(20, 8).ToArray();
        var cipherBuffer = ArrayPool<byte>.Shared.Rent(chunkSize);
        var plainBuffer = ArrayPool<byte>.Shared.Rent(chunkSize);
        var tag = new byte[TagSize];
        long total = 0;
        var chunkIndex = 0;
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var aes = new AesGcm(key, TagSize);

        try
        {
            while (total < expectedLength)
            {
                var lengthBytes = new byte[4];
                await ciphertext.ReadExactlyAsync(lengthBytes, cancellationToken);
                var count = BinaryPrimitives.ReadInt32LittleEndian(lengthBytes);
                if (count <= 0 || count > chunkSize || total + count > expectedLength) throw new InvalidDataException("Encrypted object chunk length is invalid.");
                await ciphertext.ReadExactlyAsync(cipherBuffer.AsMemory(0, count), cancellationToken);
                await ciphertext.ReadExactlyAsync(tag, cancellationToken);
                aes.Decrypt(CreateNonce(baseNonce, chunkIndex), cipherBuffer.AsSpan(0, count), tag, plainBuffer.AsSpan(0, count), CreateAad(tenantId, objectKey, chunkIndex));
                await plaintext.WriteAsync(plainBuffer.AsMemory(0, count), cancellationToken);
                hash.AppendData(plainBuffer, 0, count);
                total += count;
                chunkIndex++;
            }

            if (ciphertext.ReadByte() != -1) throw new InvalidDataException("Encrypted object contains trailing data.");
            return (total, Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant());
        }
        catch (CryptographicException exception)
        {
            throw new InvalidDataException("Encrypted object authentication failed.", exception);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(cipherBuffer.AsSpan(0, chunkSize));
            CryptographicOperations.ZeroMemory(plainBuffer.AsSpan(0, chunkSize));
            ArrayPool<byte>.Shared.Return(cipherBuffer);
            ArrayPool<byte>.Shared.Return(plainBuffer);
        }
    }

    private static async ValueTask<int> ReadChunkAsync(Stream stream, byte[] buffer, int count, CancellationToken cancellationToken)
    {
        var read = 0;
        while (read < count)
        {
            var current = await stream.ReadAsync(buffer.AsMemory(read, count - read), cancellationToken);
            if (current == 0) break;
            read += current;
        }
        return read;
    }

    private static byte[] CreateNonce(ReadOnlySpan<byte> baseNonce, int chunkIndex)
    {
        var nonce = new byte[12];
        baseNonce.CopyTo(nonce);
        BinaryPrimitives.WriteInt32BigEndian(nonce.AsSpan(8), chunkIndex);
        return nonce;
    }

    private static byte[] CreateAad(string tenantId, string objectKey, int chunkIndex)
        => Encoding.UTF8.GetBytes($"{tenantId}\n{objectKey}\n{chunkIndex}");
}
