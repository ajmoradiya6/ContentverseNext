using System.Text.Json;
using Contentverse.Modules.Configuration;
using Contentverse.Modules.FeatureFlags;
using Contentverse.Modules.Licensing;
using Contentverse.Modules.Viewer;
using Xunit;

namespace Contentverse.Modules.Viewer.Tests;

public sealed class ViewerRoutingServiceTests
{
    [Fact]
    public async Task PdfViewUsesLightweightProvider()
    {
        var decision = await CreateRouter().RouteAsync(Request("application/pdf", ".pdf", ViewerOperation.View));
        Assert.True(decision.Allowed);
        Assert.Equal(ViewerProvider.Syncfusion, decision.Provider);
        Assert.False(decision.RequiresServerPreparation);
    }

    [Fact]
    public async Task BroadFormatViewUsesLeadtools()
    {
        var decision = await CreateRouter().RouteAsync(Request("image/tiff", ".tiff", ViewerOperation.View));
        Assert.Equal(ViewerProvider.Leadtools, decision.Provider);
        Assert.True(decision.RequiresServerPreparation);
    }

    [Theory]
    [InlineData(ViewerOperation.Redact)]
    [InlineData(ViewerOperation.UnlockRedaction)]
    public async Task SecuritySensitiveOperationsAlwaysUseLeadtools(ViewerOperation operation)
    {
        var decision = await CreateRouter().RouteAsync(Request("application/pdf", ".pdf", operation));
        Assert.True(decision.Allowed);
        Assert.Equal(ViewerProvider.Leadtools, decision.Provider);
        Assert.Equal("SecuritySensitiveCapability", decision.ReasonCode);
    }

    [Fact]
    public async Task RedactionFailsClosedWhenLeadtoolsIsDisabled()
    {
        var config = new FakeConfiguration(new Dictionary<string, object?> { ["viewer.providers.leadtools-enabled"] = false });
        var decision = await CreateRouter(config).RouteAsync(Request("application/pdf", ".pdf", ViewerOperation.Redact));
        Assert.False(decision.Allowed);
        Assert.Null(decision.Provider);
        Assert.Equal("ProviderUnavailable", decision.ReasonCode);
    }

    [Fact]
    public async Task UnsupportedLightweightFormatFallsBackByCapability()
    {
        var config = new FakeConfiguration(new Dictionary<string, object?> { ["viewer.default-engine"] = "Syncfusion" });
        var decision = await CreateRouter(config).RouteAsync(Request("image/tiff", ".tiff", ViewerOperation.View));
        Assert.True(decision.Allowed);
        Assert.Equal(ViewerProvider.Leadtools, decision.Provider);
        Assert.Equal("CapabilityFallback", decision.ReasonCode);
    }

    [Fact]
    public async Task MissingPaidFeatureIsDeniedBeforeProviderSelection()
    {
        var features = new FakeFeatures(new HashSet<string> { "repository.documents" });
        var decision = await CreateRouter(features: features).RouteAsync(Request("application/pdf", ".pdf", ViewerOperation.Export));
        Assert.False(decision.Allowed);
        Assert.Equal("FeatureNotEntitled", decision.ReasonCode);
        Assert.Equal("viewer.export", decision.RequiredFeature);
    }

    private static ViewerRoutingService CreateRouter(FakeConfiguration? config = null, FakeFeatures? features = null)
        => new(config ?? new FakeConfiguration(), features ?? new FakeFeatures(), new CapturingDecisions());

    private static ViewerRoutingRequest Request(string mediaType, string extension, ViewerOperation operation)
        => new(Guid.NewGuid(), "tenant-a", null, null, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            mediaType, extension, operation, "user-a", DateTimeOffset.UtcNow);

    private sealed class FakeConfiguration(IReadOnlyDictionary<string, object?>? values = null) : IConfigurationResolver
    {
        public ValueTask<ResolvedConfigurationValue?> ResolveAsync(string tenantId, string? deploymentId, Guid? roomId, string settingKey, CancellationToken cancellationToken = default)
        {
            if (values is null || !values.TryGetValue(settingKey, out var value)) return ValueTask.FromResult<ResolvedConfigurationValue?>(null);
            var json = JsonSerializer.SerializeToElement(value);
            var type = value is bool ? ConfigurationValueType.Boolean : ConfigurationValueType.String;
            return ValueTask.FromResult<ResolvedConfigurationValue?>(new(settingKey, type, json, null, ConfigurationScope.Tenant, 1, DateTimeOffset.UtcNow));
        }
        public void InvalidateTenant(string tenantId) { }
    }

    private sealed class FakeFeatures(IReadOnlySet<string>? enabled = null) : IFeatureFlagEvaluator
    {
        public ValueTask<FeatureFlagDecision> IsEnabledAsync(string featureName, CancellationToken cancellationToken = default)
        {
            var allowed = enabled is null || enabled.Contains(featureName);
            return ValueTask.FromResult(new FeatureFlagDecision(featureName, allowed,
                allowed ? "Enabled for test." : "Not entitled for test.", LicenseTrustLevel.Signed));
        }
    }

    private sealed class CapturingDecisions : IViewerRoutingDecisionRepository
    {
        public ValueTask SaveAsync(ViewerRoutingRequest request, ViewerRoutingDecision decision, CancellationToken cancellationToken = default)
            => ValueTask.CompletedTask;
    }
}
