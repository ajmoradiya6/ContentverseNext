using Contentverse.Modules.Capture;

namespace Contentverse.Modules.Capture.Tests;

public sealed class CloudImportSourceFingerprintTests
{
    [Fact]
    public void Create_NormalizesEquivalentObjectIdentity()
    {
        var connectorId = Guid.Parse("0f7e0800-455f-40b7-a8b6-8f8b70483391");
        var updatedAt = DateTimeOffset.Parse("2026-08-11T14:00:00-05:00");

        var first = CloudImportSourceFingerprint.Create(connectorId, @"finance\invoice.pdf", 1234, updatedAt,
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA");
        var second = CloudImportSourceFingerprint.Create(connectorId, "finance/invoice.pdf", 1234,
            updatedAt.ToUniversalTime(), "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa");

        Assert.Equal(first, second);
        Assert.Matches("^[0-9a-f]{64}$", first);
    }

    [Fact]
    public void Create_ChangesWhenRemoteObjectVersionChanges()
    {
        var connectorId = Guid.NewGuid();
        var original = CloudImportSourceFingerprint.Create(connectorId, "invoice.pdf", 1234, null, null);
        var changed = CloudImportSourceFingerprint.Create(connectorId, "invoice.pdf", 1235, null, null);

        Assert.NotEqual(original, changed);
    }
}
