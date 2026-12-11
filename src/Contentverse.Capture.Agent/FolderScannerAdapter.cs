using System.Runtime.CompilerServices;
using Contentverse.Modules.Capture;

namespace Contentverse.Capture.Agent;

public sealed class FolderScannerAdapter(string inputDirectory) : IScannerAdapter
{
    private static readonly IReadOnlyDictionary<string, string> MediaTypes =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [".jpg"] = "image/jpeg",
            [".jpeg"] = "image/jpeg",
            [".png"] = "image/png",
            [".tif"] = "image/tiff",
            [".tiff"] = "image/tiff",
            [".pdf"] = "application/pdf"
        };

    private readonly string _inputDirectory = Path.GetFullPath(inputDirectory);

    public string AdapterType => "Folder";

    public ValueTask<IReadOnlyList<ScannerDevice>> DiscoverAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        IReadOnlyList<ScannerDevice> devices = Directory.Exists(_inputDirectory)
            ? [new ScannerDevice(_inputDirectory, $"Import folder: {_inputDirectory}", AdapterType, false, false)]
            : [];
        return ValueTask.FromResult(devices);
    }

    public ValueTask<ScannerCapabilities> GetCapabilitiesAsync(
        string deviceId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        EnsureDevice(deviceId);
        return ValueTask.FromResult(new ScannerCapabilities([300], ["Source"], false, false));
    }

    public async IAsyncEnumerable<ScannedPage> ScanAsync(
        ScanRequest request,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        EnsureDevice(request.DeviceId);
        if (!Directory.Exists(_inputDirectory))
            throw new DirectoryNotFoundException($"Capture input directory was not found: {_inputDirectory}");

        var files = Directory.EnumerateFiles(_inputDirectory, "*", SearchOption.TopDirectoryOnly)
            .Where(path => MediaTypes.ContainsKey(Path.GetExtension(path)))
            .OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        for (var index = 0; index < files.Length; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var path = files[index];
            var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1024 * 128,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
            yield return new ScannedPage(index + 1, Path.GetFileName(path), MediaTypes[Path.GetExtension(path)], stream);
            await Task.Yield();
        }
    }

    private void EnsureDevice(string deviceId)
    {
        if (!string.Equals(Path.GetFullPath(deviceId), _inputDirectory, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("The requested capture source does not match the configured import folder.", nameof(deviceId));
    }
}
