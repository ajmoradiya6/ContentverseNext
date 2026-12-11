namespace Contentverse.Modules.Capture;

public sealed record ScannerDevice(string DeviceId, string DisplayName, string AdapterType, bool HasFeeder, bool SupportsDuplex);
public sealed record ScannerCapabilities(IReadOnlyList<int> Resolutions, IReadOnlyList<string> ColorModes, bool HasFeeder, bool SupportsDuplex);
public sealed record ScanRequest(string DeviceId, int ResolutionDpi, string ColorMode, bool Duplex, bool UseFeeder);

public sealed class ScannerFeederEmptyException(string message, Exception? innerException = null)
    : InvalidOperationException(message, innerException);
public sealed record ScannedPage(int Ordinal, string FileName, string MediaType, Stream Content);

public interface IScannerAdapter
{
    string AdapterType { get; }
    ValueTask<IReadOnlyList<ScannerDevice>> DiscoverAsync(CancellationToken cancellationToken = default);
    ValueTask<ScannerCapabilities> GetCapabilitiesAsync(string deviceId, CancellationToken cancellationToken = default);
    IAsyncEnumerable<ScannedPage> ScanAsync(ScanRequest request, CancellationToken cancellationToken = default);
}
