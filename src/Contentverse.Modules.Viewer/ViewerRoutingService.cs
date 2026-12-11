using System.Text.Json;
using Contentverse.Modules.Configuration;
using Contentverse.Modules.FeatureFlags;

namespace Contentverse.Modules.Viewer;

public sealed class ViewerRoutingService(
    IConfigurationResolver configuration,
    IFeatureFlagEvaluator features,
    IViewerRoutingDecisionRepository decisions,
    IDocumentFormatCatalog formats,
    IDocumentCapabilityService capabilities) : IViewerRoutingService
{
    public ViewerRoutingService(
        IConfigurationResolver configuration,
        IFeatureFlagEvaluator features,
        IViewerRoutingDecisionRepository decisions)
        : this(
            configuration,
            features,
            decisions,
            new DocumentFormatCatalog(),
            new DocumentCapabilityService(new DocumentFormatCatalog(), new NoOpDocumentFormatPolicyRepository()))
    {
    }

    public async ValueTask<ViewerRoutingDecision> RouteAsync(
        ViewerRoutingRequest request,
        CancellationToken cancellationToken = default)
    {
        Validate(request);
        var requiredFeature = RequiredFeature(request.Operation);
        var capabilityDecision = await capabilities.ResolveAsync(new DocumentCapabilityRequest(
            request.TenantId,
            request.RoomId,
            request.FileExtension,
            request.MediaType,
            request.SizeBytes,
            request.CanManageDocuments), cancellationToken);
        var capability = CapabilityFor(capabilityDecision.Actions, request.Operation);
        if (!capability.Allowed)
            return await SaveAsync(
                request,
                Denied(
                    request,
                    requiredFeature,
                    capability.ReasonCode ?? "DocumentCapabilityDenied",
                    "The requested document operation is not available under the effective format policy."),
                cancellationToken);

        var entitlement = await features.IsEnabledAsync(requiredFeature, cancellationToken);
        if (!entitlement.IsEnabled)
            return await SaveAsync(
                request,
                Denied(request, requiredFeature, "FeatureNotEntitled", entitlement.Reason),
                cancellationToken);

        var definition = formats.Resolve(request.FileExtension, request.MediaType);
        if (!Supports(definition.Actions, request.Operation))
            return await SaveAsync(
                request,
                Denied(
                    request,
                    requiredFeature,
                    "FormatNotSupported",
                    $"{definition.DisplayName} does not support {request.Operation.ToString().ToLowerInvariant()}."),
                cancellationToken);

        var provider = ProviderFor(definition.Handler);
        if (provider is null)
            return await SaveAsync(
                request,
                Denied(
                    request,
                    requiredFeature,
                    "ProviderUnavailable",
                    "This format is retained for download and version history, but no active viewer handler is registered."),
                cancellationToken);

        if (!await IsProviderEnabledAsync(request, provider.Value, cancellationToken))
            return await SaveAsync(
                request,
                Denied(
                    request,
                    requiredFeature,
                    "ProviderUnavailable",
                    $"The {provider} handler is disabled for this deployment."),
                cancellationToken);

        return await SaveAsync(
            request,
            Allowed(request, requiredFeature, provider.Value, definition),
            cancellationToken);
    }

    private async ValueTask<bool> IsProviderEnabledAsync(
        ViewerRoutingRequest request,
        ViewerProvider provider,
        CancellationToken cancellationToken) =>
        provider switch
        {
            ViewerProvider.Browser => true,
            ViewerProvider.Syncfusion => await ReadBooleanAsync(
                request,
                "viewer.providers.syncfusion-enabled",
                true,
                cancellationToken),
            ViewerProvider.Specialized => await ReadBooleanAsync(
                request,
                "viewer.providers.specialized-enabled",
                false,
                cancellationToken),
            _ => false
        };

    private async ValueTask<bool> ReadBooleanAsync(
        ViewerRoutingRequest request,
        string key,
        bool fallback,
        CancellationToken cancellationToken)
    {
        var value = await configuration.ResolveAsync(
            request.TenantId,
            request.DeploymentId,
            request.RoomId,
            key,
            cancellationToken);
        return value?.Value is { ValueKind: JsonValueKind.True } ? true
            : value?.Value is { ValueKind: JsonValueKind.False } ? false
            : fallback;
    }

    private async ValueTask<ViewerRoutingDecision> SaveAsync(
        ViewerRoutingRequest request,
        ViewerRoutingDecision decision,
        CancellationToken cancellationToken)
    {
        if (!request.IsTransient) await decisions.SaveAsync(request, decision, cancellationToken);
        return decision;
    }

    private static ViewerProvider? ProviderFor(DocumentFormatHandler handler) => handler switch
    {
        DocumentFormatHandler.SyncfusionPdf => ViewerProvider.Syncfusion,
        DocumentFormatHandler.SyncfusionDocument => ViewerProvider.Syncfusion,
        DocumentFormatHandler.SyncfusionSpreadsheet => ViewerProvider.Syncfusion,
        DocumentFormatHandler.BrowserImage => ViewerProvider.Browser,
        DocumentFormatHandler.BrowserText => ViewerProvider.Browser,
        DocumentFormatHandler.BrowserVideo => ViewerProvider.Browser,
        DocumentFormatHandler.BrowserArchive => ViewerProvider.Browser,
        DocumentFormatHandler.ImagePipeline => ViewerProvider.Browser,
        DocumentFormatHandler.EmailMessage => ViewerProvider.Browser,
        DocumentFormatHandler.DjVu => ViewerProvider.Specialized,
        DocumentFormatHandler.SpecializedCad => ViewerProvider.Specialized,
        _ => null
    };

    private static bool Supports(DocumentFormatActions actions, ViewerOperation operation) => operation switch
    {
        ViewerOperation.View => actions.Preview,
        ViewerOperation.Annotate => actions.Annotate,
        ViewerOperation.Redact => actions.Redact,
        ViewerOperation.UnlockRedaction => actions.Redact,
        ViewerOperation.Split => actions.Split,
        ViewerOperation.Merge => actions.Merge,
        ViewerOperation.Print => actions.Print,
        ViewerOperation.Export => actions.Export,
        ViewerOperation.Compare => actions.Compare,
        ViewerOperation.Sign => actions.Sign,
        _ => false
    };

    private static DocumentCapabilityAction CapabilityFor(
        DocumentResolvedActions actions,
        ViewerOperation operation) => operation switch
    {
        ViewerOperation.View => actions.Preview,
        ViewerOperation.Annotate => actions.Annotate,
        ViewerOperation.Redact => actions.Redact,
        ViewerOperation.UnlockRedaction => actions.Redact,
        ViewerOperation.Split => actions.Split,
        ViewerOperation.Merge => actions.Merge,
        ViewerOperation.Print => actions.Print,
        ViewerOperation.Export => actions.Export,
        ViewerOperation.Compare => actions.Compare,
        ViewerOperation.Sign => actions.Sign,
        _ => new DocumentCapabilityAction(false, "FormatNotSupported")
    };

    private static ViewerRoutingDecision Allowed(
        ViewerRoutingRequest request,
        string feature,
        ViewerProvider provider,
        DocumentFormatDefinition definition) =>
        new(
            request.DecisionId,
            true,
            provider,
            request.Operation,
            feature,
            $"Registered{definition.Handler}",
            null,
            definition.RequiresServerPreparation,
            DateTimeOffset.UtcNow);

    private static ViewerRoutingDecision Denied(
        ViewerRoutingRequest request,
        string feature,
        string reason,
        string failure) =>
        new(
            request.DecisionId,
            false,
            null,
            request.Operation,
            feature,
            reason,
            failure,
            false,
            DateTimeOffset.UtcNow);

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
        if (request.DecisionId == Guid.Empty ||
            request.DocumentId == Guid.Empty ||
            request.VersionId == Guid.Empty ||
            (!request.IsTransient && request.ArtifactId == Guid.Empty))
            throw new ArgumentException("Viewer routing identifiers are required.");
        if (string.IsNullOrWhiteSpace(request.TenantId) || string.IsNullOrWhiteSpace(request.RequestedBy))
            throw new ArgumentException("Tenant and requesting user are required.");
        if (string.IsNullOrWhiteSpace(request.MediaType))
            throw new ArgumentException("Artifact media type is required.");
    }
}
