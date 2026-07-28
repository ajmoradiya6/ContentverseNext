namespace Contentverse.Modules.Licensing;

public interface ILicenseImportService
{
    ValueTask<LicenseImportResult> ImportUnsignedAsync(
        UnsignedLicenseDocument license,
        CancellationToken cancellationToken = default);
}
