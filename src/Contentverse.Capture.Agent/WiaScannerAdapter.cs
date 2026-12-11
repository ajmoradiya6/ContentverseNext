using System.Collections;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Contentverse.Modules.Capture;

namespace Contentverse.Capture.Agent;

[SupportedOSPlatform("windows")]
public sealed class WiaScannerAdapter : IScannerAdapter
{
    private const int ScannerDeviceType = 1;
    private const int DocumentHandlingCapabilitiesProperty = 3086;
    private const int DocumentHandlingSelectProperty = 3088;
    private const int CurrentIntentProperty = 6146;
    private const int HorizontalResolutionProperty = 6147;
    private const int VerticalResolutionProperty = 6148;
    private const int HorizontalStartPositionProperty = 6149;
    private const int VerticalStartPositionProperty = 6150;
    private const int HorizontalExtentProperty = 6151;
    private const int VerticalExtentProperty = 6152;
    private const int FeederFlag = 1;
    private const int FlatbedFlag = 2;
    private const int DuplexFlag = 4;
    private const int ColorIntent = 1;
    private const int GrayscaleIntent = 2;
    private const int TextIntent = 4;
    private const uint PaperEmptyHResult = 0x80210003;
    private const string JpegFormat = "{B96B3CAE-0728-11D3-9D7B-0000F81EF32E}";
    private const int MaximumPagesPerRun = 10_000;

    public string AdapterType => "WindowsWIA";

    public ValueTask<IReadOnlyList<ScannerDevice>> DiscoverAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        EnsureWindows();
        object? manager = null;
        try
        {
            manager = CreateManager();
            dynamic dynamicManager = manager;
            var devices = new List<ScannerDevice>();
            foreach (var item in (IEnumerable)dynamicManager.DeviceInfos)
            {
                object deviceInfo = item;
                try
                {
                    dynamic info = deviceInfo;
                    if (Convert.ToInt32(info.Type) != ScannerDeviceType) continue;
                    var id = Convert.ToString(info.DeviceID) ?? string.Empty;
                    if (string.IsNullOrWhiteSpace(id)) continue;
                    var displayName = ReadProperty(info.Properties, "Name")
                                      ?? ReadProperty(info.Properties, "Description")
                                      ?? $"WIA scanner {devices.Count + 1}";
                    var capabilities = ReadIntProperty(info.Properties, DocumentHandlingCapabilitiesProperty);
                    object? connected = null;
                    try
                    {
                        connected = info.Connect();
                        dynamic connectedDevice = connected;
                        capabilities |= ReadIntProperty(connectedDevice.Properties, DocumentHandlingCapabilitiesProperty);
                    }
                    catch (COMException)
                    {
                        // Discovery still returns a temporarily busy or offline scanner.
                    }
                    finally { Release(connected); }
                    devices.Add(new ScannerDevice(id, displayName, AdapterType,
                        (capabilities & FeederFlag) != 0, (capabilities & DuplexFlag) != 0));
                }
                finally { Release(deviceInfo); }
            }
            return ValueTask.FromResult<IReadOnlyList<ScannerDevice>>(devices);
        }
        finally { Release(manager); }
    }

    public async ValueTask<ScannerCapabilities> GetCapabilitiesAsync(
        string deviceId, CancellationToken cancellationToken = default)
    {
        var device = (await DiscoverAsync(cancellationToken)).FirstOrDefault(item =>
            string.Equals(item.DeviceId, deviceId, StringComparison.OrdinalIgnoreCase));
        if (device is null) throw new ArgumentException("The requested WIA scanner is not connected.", nameof(deviceId));
        return new ScannerCapabilities([150, 200, 300, 400, 600], ["Color", "Grayscale", "BlackAndWhite"],
            device.HasFeeder, device.SupportsDuplex);
    }

    public async IAsyncEnumerable<ScannedPage> ScanAsync(
        ScanRequest request,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        EnsureWindows();
        object? manager = null;
        object? deviceInfo = null;
        object? device = null;
        object? item = null;
        try
        {
            manager = CreateManager();
            deviceInfo = FindDevice(manager, request.DeviceId)
                ?? throw new InvalidOperationException("The selected WIA scanner is no longer connected.");
            dynamic info = deviceInfo;
            device = info.Connect();
            dynamic connectedDevice = device;
            ConfigureDevice(connectedDevice.Properties, request);
            item = connectedDevice.Items[1];
            dynamic scanItem = item;
            ConfigureItem(scanItem.Properties, request);
            AgentLog.Info($"Effective WIA scan area: {DescribeScanArea(scanItem.Properties)}.");

            for (var ordinal = 1; ordinal <= MaximumPagesPerRun; ordinal++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                object? image = null;
                object? fileData = null;
                byte[]? bytes;
                try
                {
                    image = scanItem.Transfer(JpegFormat);
                    dynamic scannedImage = image;
                    fileData = scannedImage.FileData;
                    dynamic data = fileData;
                    bytes = (byte[])data.BinaryData;
                    if (bytes.Length == 0) throw new InvalidDataException("WIA returned an empty scanned page.");
                }
                catch (COMException exception) when (request.UseFeeder && ordinal > 1 && unchecked((uint)exception.HResult) == PaperEmptyHResult)
                {
                    yield break;
                }
                catch (COMException exception) when (request.UseFeeder && unchecked((uint)exception.HResult) == PaperEmptyHResult)
                {
                    throw new ScannerFeederEmptyException(
                        "No pages were detected in the scanner document feeder. Load the pages into the feeder and try again.", exception);
                }
                finally
                {
                    Release(fileData);
                    Release(image);
                }

                yield return new ScannedPage(ordinal, $"scan-{ordinal:D6}.jpg", "image/jpeg",
                    new MemoryStream(bytes, writable: false));

                if (!request.UseFeeder) yield break;
                await Task.Yield();
            }
        }
        finally
        {
            Release(item);
            Release(device);
            Release(deviceInfo);
            Release(manager);
        }
    }

    private static object CreateManager()
    {
        var managerType = Type.GetTypeFromProgID("WIA.DeviceManager")
            ?? throw new InvalidOperationException("Windows Image Acquisition is unavailable on this computer.");
        return Activator.CreateInstance(managerType)
            ?? throw new InvalidOperationException("Windows Image Acquisition could not be started.");
    }

    private static object? FindDevice(object manager, string deviceId)
    {
        dynamic dynamicManager = manager;
        foreach (var item in (IEnumerable)dynamicManager.DeviceInfos)
        {
            object infoObject = item;
            dynamic info = infoObject;
            if (Convert.ToInt32(info.Type) == ScannerDeviceType &&
                string.Equals(Convert.ToString(info.DeviceID), deviceId, StringComparison.OrdinalIgnoreCase))
                return infoObject;
            Release(infoObject);
        }
        return null;
    }

    private static void ConfigureDevice(dynamic properties, ScanRequest request)
    {
        var handling = request.UseFeeder ? FeederFlag | (request.Duplex ? DuplexFlag : 0) : FlatbedFlag;
        TrySetProperty(properties, DocumentHandlingSelectProperty, handling);
    }

    private static void ConfigureItem(dynamic properties, ScanRequest request)
    {
        var nativeHorizontalResolution = ReadIntProperty(properties, HorizontalResolutionProperty);
        var nativeVerticalResolution = ReadIntProperty(properties, VerticalResolutionProperty);
        var nativeHorizontalExtent = ReadIntPropertyMaximum(properties, HorizontalExtentProperty);
        var nativeVerticalExtent = ReadIntPropertyMaximum(properties, VerticalExtentProperty);
        var horizontalExtent = ScaleExtent(nativeHorizontalExtent, nativeHorizontalResolution, request.ResolutionDpi);
        var verticalExtent = ScaleExtent(nativeVerticalExtent, nativeVerticalResolution, request.ResolutionDpi);

        TrySetProperty(properties, HorizontalResolutionProperty, request.ResolutionDpi);
        TrySetProperty(properties, VerticalResolutionProperty, request.ResolutionDpi);
        TrySetProperty(properties, CurrentIntentProperty, request.ColorMode switch
        {
            "Grayscale" => GrayscaleIntent,
            "BlackAndWhite" => TextIntent,
            _ => ColorIntent
        });
        // Several WIA drivers retain the pixel rectangle from their previous resolution. For example,
        // a Letter-sized 150-DPI extent (1275 x 1650) becomes only a partial-page capture after the
        // resolution is changed to 300 DPI. Scale the native full-page rectangle with the DPI ratio;
        // these drivers keep reporting their old SubTypeMax even after the resolution changes.
        TrySetOptionalProperty(properties, HorizontalStartPositionProperty, 0);
        TrySetOptionalProperty(properties, VerticalStartPositionProperty, 0);
        if (request.UseFeeder)
        {
            TrySetOptionalProperty(properties, HorizontalExtentProperty, horizontalExtent);
            TrySetOptionalProperty(properties, VerticalExtentProperty, verticalExtent);
        }
        else
        {
            TrySetProperty(properties, HorizontalExtentProperty, horizontalExtent);
            TrySetProperty(properties, VerticalExtentProperty, verticalExtent);
        }
    }

    private static void TrySetProperty(dynamic properties, int propertyId, object value)
    {
        foreach (var item in (IEnumerable)properties)
        {
            object propertyObject = item;
            try
            {
                dynamic property = propertyObject;
                if (Convert.ToInt32(property.PropertyID) == propertyId)
                {
                    property.Value = value;
                    return;
                }
            }
            finally { Release(propertyObject); }
        }
    }

    private static int ReadIntPropertyMaximum(dynamic properties, int propertyId)
    {
        foreach (var item in (IEnumerable)properties)
        {
            object propertyObject = item;
            try
            {
                dynamic property = propertyObject;
                if (Convert.ToInt32(property.PropertyID) != propertyId) continue;
                var maximum = Convert.ToInt32(property.SubTypeMax);
                return maximum > 0 ? maximum : Convert.ToInt32(property.Value);
            }
            catch (COMException)
            {
                return 0;
            }
            finally { Release(propertyObject); }
        }
        return 0;
    }

    private static void TrySetOptionalProperty(dynamic properties, int propertyId, object value)
    {
        try { TrySetProperty(properties, propertyId, value); }
        catch (COMException)
        {
            // Optional scan-area controls are not exposed consistently by all WIA feeder drivers.
        }
    }

    private static int ReadIntProperty(dynamic properties, int propertyId)
    {
        foreach (var item in (IEnumerable)properties)
        {
            object propertyObject = item;
            try
            {
                dynamic property = propertyObject;
                if (Convert.ToInt32(property.PropertyID) == propertyId)
                    return Convert.ToInt32(property.Value);
            }
            catch { return 0; }
            finally { Release(propertyObject); }
        }
        return 0;
    }

    private static string DescribeScanArea(dynamic properties) =>
        $"{ReadIntProperty(properties, HorizontalExtentProperty)} x " +
        $"{ReadIntProperty(properties, VerticalExtentProperty)} px at " +
        $"{ReadIntProperty(properties, HorizontalResolutionProperty)} x " +
        $"{ReadIntProperty(properties, VerticalResolutionProperty)} DPI, origin " +
        $"{ReadIntProperty(properties, HorizontalStartPositionProperty)}," +
        $"{ReadIntProperty(properties, VerticalStartPositionProperty)}";

    private static int ScaleExtent(int nativeExtent, int nativeResolution, int targetResolution)
    {
        if (nativeExtent < 1) return 1;
        if (nativeResolution < 1 || targetResolution < 1) return nativeExtent;
        return Math.Max(1, (int)Math.Round(
            nativeExtent * (double)targetResolution / nativeResolution,
            MidpointRounding.AwayFromZero));
    }

    private static string? ReadProperty(dynamic properties, string name)
    {
        foreach (var item in (IEnumerable)properties)
        {
            object propertyObject = item;
            try
            {
                dynamic property = propertyObject;
                if (string.Equals(Convert.ToString(property.Name), name, StringComparison.OrdinalIgnoreCase))
                    return Convert.ToString(property.Value);
            }
            finally { Release(propertyObject); }
        }
        return null;
    }

    private static void Release(object? value)
    {
        if (value is null || !Marshal.IsComObject(value)) return;
        try { Marshal.FinalReleaseComObject(value); } catch { /* Best-effort COM cleanup. */ }
    }

    private static void EnsureWindows()
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("The WIA scanner adapter requires Windows.");
    }
}
