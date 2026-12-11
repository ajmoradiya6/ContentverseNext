using Contentverse.Modules.Capture;

namespace Contentverse.Capture.Agent;

public static class ScannerSettingResolver
{
    public static ScanRequest Resolve(
        IReadOnlyDictionary<string, string> settings,
        string? preferredDeviceId,
        IReadOnlyList<ScannerDevice> devices)
    {
        if (devices.Count == 0) throw new ArgumentException("At least one scanner is required.", nameof(devices));
        var configuredDevice = Value(settings, "deviceId") ?? preferredDeviceId;
        var device = configuredDevice is null
            ? devices[0]
            : devices.FirstOrDefault(item => string.Equals(item.DeviceId, configuredDevice, StringComparison.OrdinalIgnoreCase))
              ?? throw new InvalidOperationException($"The configured scanner '{configuredDevice}' is not connected.");
        var dpi = ParseInt(Value(settings, "dpi") ?? Value(settings, "resolutionDpi"), 300, 75, 1200);
        var colorMode = NormalizeColorMode(Value(settings, "colorMode"));
        var useFeeder = ParseBool(Value(settings, "useFeeder") ?? Value(settings, "feeder"), device.HasFeeder) && device.HasFeeder;
        var duplex = ParseBool(Value(settings, "duplex"), false) && useFeeder && device.SupportsDuplex;
        return new ScanRequest(device.DeviceId, dpi, colorMode, duplex, useFeeder);
    }

    private static string? Value(IReadOnlyDictionary<string, string> settings, string key) =>
        settings.FirstOrDefault(item => string.Equals(item.Key, key, StringComparison.OrdinalIgnoreCase)).Value;

    private static int ParseInt(string? value, int fallback, int minimum, int maximum) =>
        int.TryParse(value, out var parsed) ? Math.Clamp(parsed, minimum, maximum) : fallback;

    private static bool ParseBool(string? value, bool fallback) =>
        bool.TryParse(value, out var parsed) ? parsed : fallback;

    private static string NormalizeColorMode(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        "color" => "Color",
        "grayscale" or "gray" or "greyscale" => "Grayscale",
        "blackandwhite" or "black-and-white" or "binary" or "text" => "BlackAndWhite",
        _ => "Color"
    };
}
