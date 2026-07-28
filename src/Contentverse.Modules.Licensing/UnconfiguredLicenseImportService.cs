namespace Contentverse.Modules.Licensing;

public sealed class UnconfiguredLicenseImportService : ILicenseImportService
{
    public ValueTask<LicenseImportResult> ImportUnsignedAsync(
        UnsignedLicenseDocument license,
        CancellationToken cancellationToken = default)
    {
        throw new InvalidOperationException("License import requires PostgreSQL persistence.");
    }
}
