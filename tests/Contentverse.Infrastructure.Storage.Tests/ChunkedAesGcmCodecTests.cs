using System.Security.Cryptography;
using Contentverse.Infrastructure.Storage;
using Xunit;

namespace Contentverse.Infrastructure.Storage.Tests;

public sealed class ChunkedAesGcmCodecTests
{
    [Fact]
    public async Task RoundTripPreservesLargeContentAndHash()
    {
        var sourceBytes = RandomNumberGenerator.GetBytes(200_000);
        var key = RandomNumberGenerator.GetBytes(32);
        await using var source = new MemoryStream(sourceBytes);
        await using var encrypted = new MemoryStream();

        var write = await ChunkedAesGcmCodec.EncryptAsync(source, encrypted, key, "tenant-a", "objects/test", 65536);
        encrypted.Position = 0;
        await using var result = new MemoryStream();
        var read = await ChunkedAesGcmCodec.DecryptAsync(encrypted, result, key, "tenant-a", "objects/test");

        Assert.Equal(sourceBytes, result.ToArray());
        Assert.Equal(sourceBytes.Length, write.PlaintextLength);
        Assert.Equal(write.PlaintextSha256, read.Sha256);
    }

    [Fact]
    public async Task TamperedChunkIsRejected()
    {
        var key = RandomNumberGenerator.GetBytes(32);
        await using var encrypted = new MemoryStream();
        await ChunkedAesGcmCodec.EncryptAsync(new MemoryStream("sensitive content"u8.ToArray()), encrypted, key, "tenant-a", "objects/test", 65536);
        var bytes = encrypted.ToArray();
        bytes[35] ^= 0x40;

        await Assert.ThrowsAsync<InvalidDataException>(async () =>
            await ChunkedAesGcmCodec.DecryptAsync(new MemoryStream(bytes), new MemoryStream(), key, "tenant-a", "objects/test"));
    }

    [Fact]
    public async Task ObjectCannotBeMovedAcrossTenantOrKeyName()
    {
        var key = RandomNumberGenerator.GetBytes(32);
        await using var encrypted = new MemoryStream();
        await ChunkedAesGcmCodec.EncryptAsync(new MemoryStream("content"u8.ToArray()), encrypted, key, "tenant-a", "objects/a", 65536);

        await Assert.ThrowsAsync<InvalidDataException>(async () =>
            await ChunkedAesGcmCodec.DecryptAsync(new MemoryStream(encrypted.ToArray()), new MemoryStream(), key, "tenant-b", "objects/a"));
    }
}
