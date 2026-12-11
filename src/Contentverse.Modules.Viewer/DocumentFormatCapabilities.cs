namespace Contentverse.Modules.Viewer;

public enum DocumentFormatHandler
{
    SyncfusionPdf,
    SyncfusionDocument,
    SyncfusionSpreadsheet,
    BrowserImage,
    BrowserText,
    BrowserVideo,
    BrowserArchive,
    ImagePipeline,
    EmailMessage,
    DjVu,
    SpecializedCad,
    DownloadOnly
}

public sealed record DocumentFormatActions(
    bool Store,
    bool Preview,
    bool Edit,
    bool Annotate,
    bool Redact,
    bool Split,
    bool Merge,
    bool Print,
    bool Export,
    bool Compare,
    bool Sign,
    bool Index,
    bool Thumbnail,
    bool Download,
    bool CreateVersion);

public sealed record DocumentFormatDefinition(
    string FormatCode,
    string DisplayName,
    DocumentFormatHandler Handler,
    IReadOnlySet<string> Extensions,
    IReadOnlySet<string> MediaTypes,
    DocumentFormatActions Actions,
    bool RequiresServerPreparation);

public sealed record DocumentFormatPolicy(
    string TenantId,
    Guid? RoomId,
    string FormatCode,
    bool? UploadEnabled,
    long? MaxSizeBytes,
    IReadOnlyDictionary<string, bool> ActionOverrides,
    long RowVersion);

public sealed record DocumentCapabilityRequest(
    string TenantId,
    Guid? RoomId,
    string FileName,
    string? MediaType,
    long SizeBytes,
    bool CanManageDocuments);

public sealed record DocumentCapabilityAction(bool Allowed, string? ReasonCode);

public sealed record DocumentResolvedActions(
    DocumentCapabilityAction Store,
    DocumentCapabilityAction Preview,
    DocumentCapabilityAction Edit,
    DocumentCapabilityAction Annotate,
    DocumentCapabilityAction Redact,
    DocumentCapabilityAction Split,
    DocumentCapabilityAction Merge,
    DocumentCapabilityAction Print,
    DocumentCapabilityAction Export,
    DocumentCapabilityAction Compare,
    DocumentCapabilityAction Sign,
    DocumentCapabilityAction Index,
    DocumentCapabilityAction Thumbnail,
    DocumentCapabilityAction Download,
    DocumentCapabilityAction CreateVersion);

public sealed record DocumentCapabilityDecision(
    string FormatCode,
    string DisplayName,
    DocumentFormatHandler Handler,
    string Extension,
    string MediaType,
    bool RequiresServerPreparation,
    string PolicyScope,
    long? MaxSizeBytes,
    DocumentResolvedActions Actions);

public interface IDocumentFormatCatalog
{
    DocumentFormatDefinition Resolve(string fileNameOrExtension, string? mediaType);
    IReadOnlyCollection<DocumentFormatDefinition> List();
}

public interface IDocumentFormatPolicyRepository
{
    ValueTask<DocumentFormatPolicy?> ResolveAsync(
        string tenantId,
        Guid? roomId,
        string formatCode,
        CancellationToken cancellationToken = default);
}

public interface IDocumentCapabilityService
{
    ValueTask<DocumentCapabilityDecision> ResolveAsync(
        DocumentCapabilityRequest request,
        CancellationToken cancellationToken = default);
}

public sealed class NoOpDocumentFormatPolicyRepository : IDocumentFormatPolicyRepository
{
    public ValueTask<DocumentFormatPolicy?> ResolveAsync(
        string tenantId,
        Guid? roomId,
        string formatCode,
        CancellationToken cancellationToken = default) =>
        ValueTask.FromResult<DocumentFormatPolicy?>(null);
}
