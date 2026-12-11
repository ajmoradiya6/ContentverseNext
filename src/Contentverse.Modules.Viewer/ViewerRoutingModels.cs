namespace Contentverse.Modules.Viewer;

public enum ViewerProvider { Leadtools, Syncfusion, Browser, Specialized }
public enum ViewerOperation { View, Annotate, Redact, UnlockRedaction, Split, Merge, Print, Export, Compare, Sign }

public sealed record ViewerRoutingRequest(
    Guid DecisionId,
    string TenantId,
    string? DeploymentId,
    Guid? RoomId,
    Guid DocumentId,
    Guid VersionId,
    Guid ArtifactId,
    string MediaType,
    string FileExtension,
    ViewerOperation Operation,
    string RequestedBy,
    DateTimeOffset RequestedAt,
    long SizeBytes = 0,
    bool CanManageDocuments = false)
{
    // Pending files have no persisted artifact yet; still apply the same routing policy.
    public bool IsTransient { get; init; }
}

public sealed record ViewerRoutingDecision(
    Guid DecisionId,
    bool Allowed,
    ViewerProvider? Provider,
    ViewerOperation Operation,
    string RequiredFeature,
    string ReasonCode,
    string? FailureReason,
    bool RequiresServerPreparation,
    DateTimeOffset DecidedAt);

public interface IViewerRoutingDecisionRepository
{
    ValueTask SaveAsync(ViewerRoutingRequest request, ViewerRoutingDecision decision, CancellationToken cancellationToken = default);
}

public interface IViewerRoutingService
{
    ValueTask<ViewerRoutingDecision> RouteAsync(ViewerRoutingRequest request, CancellationToken cancellationToken = default);
}
