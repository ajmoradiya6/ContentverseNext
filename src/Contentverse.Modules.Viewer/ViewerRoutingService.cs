using System.Text.Json;
using Contentverse.Modules.Configuration;
using Contentverse.Modules.FeatureFlags;

namespace Contentverse.Modules.Viewer;

public sealed class ViewerRoutingService(
    IConfigurationResolver configuration,
    IFeatureFlagEvaluator features,
    IViewerRoutingDecisionRepository decisions) : IViewerRoutingService
{
    private static readonly HashSet<string> PdfExtensions = new(StringComparer.OrdinalIgnoreCase) { ".pdf" };
    private static readonly HashSet<string> OfficeExtensions = new(StringComparer.OrdinalIgnoreCase)
        { ".doc", ".docx", ".xls", ".xlsx", ".ppt", ".pptx", ".odt", ".ods", ".odp" };

    public async ValueTask<ViewerRoutingDecision> RouteAsync(ViewerRoutingRequest request, CancellationToken cancellationToken = default)
    {
        Validate(request);
        var requiredFeature = RequiredFeature(request.Operation);
        var entitlement = await features.IsEnabledAsync(requiredFeature, cancellationToken);
        if (!entitlement.IsEnabled)
            return await SaveAsync(request, Denied(request, requiredFeature, "FeatureNotEntitled", entitlement.Reason), cancellationToken);

        var leadtoolsEnabled = await ReadBooleanAsync(request, "viewer.providers.leadtools-enabled", true, cancellationToken);
        var syncfusionEnabled = await ReadBooleanAsync(request, "viewer.providers.syncfusion-enabled", true, cancellationToken);
        var fallbackEnabled = await ReadBooleanAsync(request, "viewer.capability-fallback-enabled", true, cancellationToken);
        var automaticEnabled = await ReadBooleanAsync(request, "viewer.automatic-engine-selection", true, cancellationToken);
        var mode = await ReadModeAsync(request, cancellationToken);

        ViewerProvider preferred;
        string reason;
        if (request.Operation is ViewerOperation.Redact or ViewerOperation.UnlockRedaction)
        {
            preferred = ViewerProvider.Leadtools;
            reason = "SecuritySensitiveCapability";
        }
        else if (string.Equals(mode, "BroadFormat", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(mode, "Leadtools", StringComparison.OrdinalIgnoreCase))
        {
            preferred = ViewerProvider.Leadtools;
            reason = "ConfiguredBroadFormat";
        }
        else if (string.Equals(mode, "Lightweight", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(mode, "Syncfusion", StringComparison.OrdinalIgnoreCase))
        {
            preferred = ViewerProvider.Syncfusion;
            reason = "ConfiguredLightweight";
        }
        else
        {
            preferred = SupportsSyncfusion(request) ? ViewerProvider.Syncfusion : ViewerProvider.Leadtools;
            reason = preferred == ViewerProvider.Syncfusion ? "AutomaticLightweight" : "AutomaticBroadFormat";
        }

        if (!automaticEnabled && string.Equals(mode, "Automatic", StringComparison.OrdinalIgnoreCase))
        {
            var defaultEngine = await ReadStringAsync(request, "viewer.default-engine", "Leadtools", cancellationToken);
            preferred = string.Equals(defaultEngine, "Syncfusion", StringComparison.OrdinalIgnoreCase)
                ? ViewerProvider.Syncfusion : ViewerProvider.Leadtools;
            reason = "ConfiguredDefault";
        }

        if (IsEnabled(preferred, leadtoolsEnabled, syncfusionEnabled) && Supports(preferred, request))
            return await SaveAsync(request, Allowed(request, requiredFeature, preferred, reason), cancellationToken);

        var alternate = preferred == ViewerProvider.Syncfusion ? ViewerProvider.Leadtools : ViewerProvider.Syncfusion;
        var securitySensitive = request.Operation is ViewerOperation.Redact or ViewerOperation.UnlockRedaction;
        if (fallbackEnabled && !securitySensitive && IsEnabled(alternate, leadtoolsEnabled, syncfusionEnabled) && Supports(alternate, request))
            return await SaveAsync(request, Allowed(request, requiredFeature, alternate, "CapabilityFallback"), cancellationToken);

        var failure = securitySensitive
            ? "The broad-format provider required for redaction is unavailable. The operation was not downgraded."
            : "No enabled viewer provider can safely perform this operation for the document format.";
        return await SaveAsync(request, Denied(request, requiredFeature, "ProviderUnavailable", failure), cancellationToken);
    }

    private async ValueTask<ViewerRoutingDecision> SaveAsync(ViewerRoutingRequest request, ViewerRoutingDecision decision, CancellationToken cancellationToken)
    {
        await decisions.SaveAsync(request, decision, cancellationToken);
        return decision;
    }

    private async ValueTask<string> ReadModeAsync(ViewerRoutingRequest request, CancellationToken cancellationToken)
    {
        var setting = IsPdf(request) ? "viewer.pdf-mode" : OfficeExtensions.Contains(request.FileExtension) ? "viewer.office-mode" : "viewer.default-engine";
        return await ReadStringAsync(request, setting, "Automatic", cancellationToken);
    }

    private async ValueTask<bool> ReadBooleanAsync(ViewerRoutingRequest request, string key, bool fallback, CancellationToken cancellationToken)
    {
        var value = await configuration.ResolveAsync(request.TenantId, request.DeploymentId, request.RoomId, key, cancellationToken);
        return value?.Value is { ValueKind: JsonValueKind.True } ? true
            : value?.Value is { ValueKind: JsonValueKind.False } ? false : fallback;
    }

    private async ValueTask<string> ReadStringAsync(ViewerRoutingRequest request, string key, string fallback, CancellationToken cancellationToken)
    {
        var value = await configuration.ResolveAsync(request.TenantId, request.DeploymentId, request.RoomId, key, cancellationToken);
        return value?.Value is { ValueKind: JsonValueKind.String } json ? json.GetString() ?? fallback : fallback;
    }

    private static bool Supports(ViewerProvider provider, ViewerRoutingRequest request)
        => provider == ViewerProvider.Leadtools || SupportsSyncfusion(request);

    private static bool SupportsSyncfusion(ViewerRoutingRequest request)
    {
        if (request.Operation is ViewerOperation.Redact or ViewerOperation.UnlockRedaction or ViewerOperation.Compare) return false;
        if (IsPdf(request)) return true;
        return OfficeExtensions.Contains(request.FileExtension) && request.Operation is ViewerOperation.View or ViewerOperation.Annotate or ViewerOperation.Print or ViewerOperation.Export or ViewerOperation.Sign;
    }

    private static bool IsPdf(ViewerRoutingRequest request)
        => string.Equals(request.MediaType, "application/pdf", StringComparison.OrdinalIgnoreCase) || PdfExtensions.Contains(request.FileExtension);

    private static bool IsEnabled(ViewerProvider provider, bool leadtools, bool syncfusion)
        => provider == ViewerProvider.Leadtools ? leadtools : syncfusion;

    private static ViewerRoutingDecision Allowed(ViewerRoutingRequest request, string feature, ViewerProvider provider, string reason)
        => new(request.DecisionId, true, provider, request.Operation, feature, reason, null,
            provider == ViewerProvider.Leadtools || !IsPdf(request), DateTimeOffset.UtcNow);

    private static ViewerRoutingDecision Denied(ViewerRoutingRequest request, string feature, string reason, string failure)
        => new(request.DecisionId, false, null, request.Operation, feature, reason, failure, false, DateTimeOffset.UtcNow);

    private static string RequiredFeature(ViewerOperation operation) => operation switch
    {
        ViewerOperation.View => "repository.documents",
        ViewerOperation.Annotate => "viewer.annotations",
        ViewerOperation.Redact => "viewer.redaction",
        ViewerOperation.UnlockRedaction => "viewer.redaction.unlock",
        ViewerOperation.Split => "viewer.split",
        ViewerOperation.Merge => "viewer.merge",
        ViewerOperation.Print => "viewer.print",
        ViewerOperation.Export => "viewer.export",
        ViewerOperation.Compare => "viewer.compare",
        ViewerOperation.Sign => "viewer.digital-signature",
        _ => throw new ArgumentOutOfRangeException(nameof(operation))
    };

    private static void Validate(ViewerRoutingRequest request)
    {
        if (request.DecisionId == Guid.Empty || request.DocumentId == Guid.Empty || request.VersionId == Guid.Empty || request.ArtifactId == Guid.Empty)
            throw new ArgumentException("Viewer routing identifiers are required.");
        if (string.IsNullOrWhiteSpace(request.TenantId) || string.IsNullOrWhiteSpace(request.RequestedBy))
            throw new ArgumentException("Tenant and requesting user are required.");
        if (string.IsNullOrWhiteSpace(request.MediaType)) throw new ArgumentException("Artifact media type is required.");
    }
}
