using Contentverse.Capture.Agent;
using Contentverse.Modules.Capture;

namespace Contentverse.Modules.Capture.Tests;

public sealed class CaptureAgentTests
{
    [Fact]
    public void LaunchUri_ParsesSessionAndToken()
    {
        var sessionId = Guid.NewGuid();
        var parsed = CaptureLaunchUri.Parse($"contentverse-capture://start/{sessionId:N}?token=A%2BB%2FC");

        Assert.Equal(sessionId, parsed.SessionId);
        Assert.Equal("A+B/C", parsed.Token);
    }

    [Fact]
    public void LaunchUri_RejectsUnexpectedScheme()
    {
        Assert.Throws<ArgumentException>(() =>
            CaptureLaunchUri.Parse($"https://start/{Guid.NewGuid():N}?token=value"));
    }

    [Fact]
    public void ScannerSetupUri_ParsesNonceAndExactOrigin()
    {
        var parsed = ScannerSetupLaunchUri.Parse(
            "contentverse-capture://setup/0123456789abcdef0123456789abcdef?origin=http%3A%2F%2Flocalhost%3A5173");

        Assert.Equal("0123456789abcdef0123456789abcdef", parsed.Nonce);
        Assert.Equal("http://localhost:5173", parsed.Origin);
    }

    [Theory]
    [InlineData("contentverse-capture://setup/short?origin=http%3A%2F%2Flocalhost%3A5173")]
    [InlineData("contentverse-capture://setup/0123456789abcdef0123456789abcdef?origin=not-a-url")]
    public void ScannerSetupUri_RejectsInvalidDiscoveryRequests(string uri)
    {
        Assert.Throws<ArgumentException>(() => ScannerSetupLaunchUri.Parse(uri));
    }

    [Fact]
    public void ScannerSettings_UseProfileDefaultsAndDeviceCapabilities()
    {
        var device = new ScannerDevice("scanner-1", "Scanner", "WindowsWIA", true, true);
        var settings = new Dictionary<string, string>
        {
            ["dpi"] = "400",
            ["colorMode"] = "grayscale",
            ["useFeeder"] = "true",
            ["duplex"] = "true"
        };

        var request = ScannerSettingResolver.Resolve(settings, null, [device]);

        Assert.Equal("scanner-1", request.DeviceId);
        Assert.Equal(400, request.ResolutionDpi);
        Assert.Equal("Grayscale", request.ColorMode);
        Assert.True(request.UseFeeder);
        Assert.True(request.Duplex);
    }

    [Fact]
    public void ScannerSettings_DisableUnsupportedFeederAndDuplex()
    {
        var device = new ScannerDevice("flatbed", "Flatbed", "WindowsWIA", false, false);
        var settings = new Dictionary<string, string> { ["useFeeder"] = "true", ["duplex"] = "true" };

        var request = ScannerSettingResolver.Resolve(settings, null, [device]);

        Assert.False(request.UseFeeder);
        Assert.False(request.Duplex);
    }
}
