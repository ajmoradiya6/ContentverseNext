using Contentverse.Modules.Capture;
using System.Net;

namespace Contentverse.Capture.Agent;

public static class CaptureAgentApplication
{
    public static async Task<int> RunAsync(string[] arguments, CancellationToken cancellationToken = default)
    {
        var options = AgentArguments.Parse(arguments);

        if (options.Has("register-protocol"))
        {
            var api = options.Required("api");
            var deviceId = options.Value("device");
            AgentConfiguration.RegisterProtocol(api, deviceId);
            Console.WriteLine($"Contentverse scanner integration registered for {api.TrimEnd('/')}.");
            return 0;
        }

        if (options.Has("list-scanners"))
        {
            if (!OperatingSystem.IsWindows())
                throw new PlatformNotSupportedException("Scanner discovery currently requires Windows WIA.");
            var adapter = new WiaScannerAdapter();
            var devices = await adapter.DiscoverAsync(cancellationToken);
            if (devices.Count == 0)
            {
                Console.WriteLine("No WIA scanners were found.");
                return 3;
            }
            foreach (var device in devices)
                Console.WriteLine($"{device.DeviceId}\t{device.DisplayName}\tFeeder={device.HasFeeder}\tDuplex={device.SupportsDuplex}");
            return 0;
        }

        if (options.Value("launch") is { } launchValue)
        {
            var configuration = AgentConfiguration.Load();
            if (ScannerSetupLaunchUri.IsSetup(launchValue))
                return await RunScannerSetupAsync(ScannerSetupLaunchUri.Parse(launchValue), cancellationToken);
            if (WatchLaunchUri.IsWatch(launchValue))
            {
                var watch = WatchLaunchUri.Parse(launchValue);
                return await WatchedFolderAgent.RunAsync(configuration.ApiBaseUrl, watch.WatchId, watch.Token,
                    cancellationToken);
            }
            var launch = CaptureLaunchUri.Parse(launchValue);
            try
            {
                return await RunScannerAsync(configuration.ApiBaseUrl, launch.SessionId, launch.Token,
                    configuration.PreferredDeviceId, cancellationToken);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                await CaptureSessionUploader.TryReportFailureAsync(configuration.ApiBaseUrl, launch.SessionId,
                    launch.Token, "ScannerCaptureFailed", "Scanner capture failed.", CancellationToken.None);
                throw;
            }
        }

        if (options.Value("input") is { } inputDirectory)
        {
            return await RunFolderAsync(options.Required("api"), options.RequiredGuid("session"),
                options.Required("token"), inputDirectory, cancellationToken);
        }

        if (options.Has("scan"))
        {
            return await RunScannerAsync(options.Required("api"), options.RequiredGuid("session"),
                options.Required("token"), options.Value("device"), cancellationToken);
        }

        if (options.Has("watch"))
        {
            return await WatchedFolderAgent.RunAsync(options.Required("api"), options.RequiredGuid("watch-id"),
                options.Required("token"), cancellationToken);
        }

        Console.Error.WriteLine("Usage:");
        Console.Error.WriteLine("  Contentverse.Capture.Agent --register-protocol --api <url> [--device <id>]");
        Console.Error.WriteLine("  Contentverse.Capture.Agent --list-scanners");
        Console.Error.WriteLine("  Contentverse.Capture.Agent --scan --api <url> --session <guid> --token <token> [--device <id>]");
        Console.Error.WriteLine("  Contentverse.Capture.Agent --api <url> --session <guid> --token <token> --input <folder>");
        Console.Error.WriteLine("  Contentverse.Capture.Agent --watch --api <url> --watch-id <guid> --token <token>");
        return 2;
    }

    private static async Task<int> RunScannerSetupAsync(
        ScannerSetupLaunchUri launch, CancellationToken cancellationToken)
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("Local scanner discovery currently requires Windows WIA.");
        try
        {
            await LocalScannerBridge.RunAsync(launch, cancellationToken);
            return 0;
        }
        catch (HttpListenerException exception) when (exception.ErrorCode == 183)
        {
            // Another discovery bridge is already active. The browser can use that instance after relaunching.
            AgentLog.Info("Scanner discovery bridge is already running.");
            return 0;
        }
    }

    private static async Task<int> RunFolderAsync(
        string api, Guid sessionId, string token, string inputDirectory, CancellationToken cancellationToken)
    {
        var adapter = new FolderScannerAdapter(inputDirectory);
        var devices = await adapter.DiscoverAsync(cancellationToken);
        if (devices.Count == 0)
        {
            Console.Error.WriteLine($"Input folder was not found: {Path.GetFullPath(inputDirectory)}");
            return 3;
        }

        var request = new ScanRequest(devices[0].DeviceId, 300, "Source", false, false);
        return await CaptureSessionUploader.RunAsync(api, sessionId, token, adapter, request, cancellationToken);
    }

    private static async Task<int> RunScannerAsync(
        string api, Guid sessionId, string token, string? preferredDeviceId, CancellationToken cancellationToken)
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("Direct scanner capture currently requires the Windows WIA adapter.");

        var session = await CaptureSessionUploader.GetSessionAsync(api, sessionId, token, cancellationToken);
        var adapter = new WiaScannerAdapter();
        var devices = await adapter.DiscoverAsync(cancellationToken);
        if (devices.Count == 0)
            throw new InvalidOperationException("No Windows WIA scanner is connected. Connect and power on a scanner, then retry.");

        var settings = ScannerSettingResolver.Resolve(session.ScannerSettings, preferredDeviceId, devices);
        AgentLog.Info($"Starting WIA scan on '{settings.DeviceId}' at {settings.ResolutionDpi} DPI, " +
                      $"mode {settings.ColorMode}, feeder {settings.UseFeeder}, duplex {settings.Duplex}.");
        try
        {
            return await CaptureSessionUploader.RunAsync(api, sessionId, token, adapter, settings, cancellationToken,
                startOrdinal: session.PageCount + 1,
                completeSession: !CaptureSessionSettings.UsesInteractiveReview(session.ScannerSettings));
        }
        catch (ScannerFeederEmptyException) when (session.PageCount > 0)
        {
            await CaptureSessionUploader.TryReportAcquisitionCompleteAsync(api, sessionId, token, cancellationToken);
            AgentLog.Info($"No additional pages were available for capture session {sessionId:D}.");
            return 0;
        }
    }
}

internal sealed class AgentArguments
{
    private readonly Dictionary<string, string?> _values;
    private AgentArguments(Dictionary<string, string?> values) => _values = values;

    public static AgentArguments Parse(string[] arguments)
    {
        var values = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        for (var index = 0; index < arguments.Length; index++)
        {
            var argument = arguments[index];
            if (!argument.StartsWith("--", StringComparison.Ordinal)) continue;
            var key = argument[2..];
            var value = index + 1 < arguments.Length && !arguments[index + 1].StartsWith("--", StringComparison.Ordinal)
                ? arguments[++index]
                : null;
            values[key] = value;
        }
        return new AgentArguments(values);
    }

    public bool Has(string key) => _values.ContainsKey(key);
    public string? Value(string key) => _values.TryGetValue(key, out var value) ? value : null;
    public string Required(string key) => Value(key) is { Length: > 0 } value
        ? value
        : throw new ArgumentException($"--{key} is required.");
    public Guid RequiredGuid(string key) => Guid.TryParse(Required(key), out var value)
        ? value
        : throw new ArgumentException($"--{key} must be a valid GUID.");
}
