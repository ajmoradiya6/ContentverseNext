using System.Text.Json;

namespace Contentverse.Modules.Forms;

public enum FormLifecycleStatus { DraftOnly, Published, Paused, Archived }
public enum FormVersionLifecycle { Draft, Published, Superseded, Retired }
public enum FormStartMode { BlankWeb, UploadPdf, Template }
public enum FormAccessMode { Public, VerifiedEmail, InvitationOnly }
public enum FormPublicationStatus { Active, Paused, Expired, Revoked }

public sealed record FormSummary(
    Guid FormId,
    string FormCode,
    string Name,
    string? Description,
    FormLifecycleStatus Status,
    FormAccessMode? AccessMode,
    long SubmissionCount,
    long RowVersion,
    DateTimeOffset UpdatedAt);

public sealed record FormVersionDefinition(
    Guid FormVersionId,
    int VersionNumber,
    FormVersionLifecycle Lifecycle,
    string SchemaVersion,
    JsonElement Definition,
    string DefinitionHash,
    Guid? PdfTemplateObjectId,
    Guid? RoomId,
    Guid? BaseFolderId,
    Guid? DocumentTypeId,
    long? DocumentTypeRowVersion,
    Guid? WorkflowId,
    int? WorkflowVersion,
    string? DestinationPattern,
    JsonElement Mapping,
    JsonElement AccessPolicy,
    long RowVersion,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

public sealed record FormDefinition(
    Guid FormId,
    string TenantId,
    string FormCode,
    string Name,
    string? Description,
    FormLifecycleStatus Status,
    Guid? CurrentDraftVersionId,
    Guid? CurrentPublishedVersionId,
    long RowVersion,
    FormVersionDefinition? Draft,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

public sealed record CreateFormCommand(
    string TenantId,
    string FormCode,
    string Name,
    string? Description,
    FormStartMode StartMode,
    string ChangedBy,
    Guid? SourceFormId = null);

public sealed record SaveFormDraftCommand(
    string TenantId,
    Guid FormId,
    string Name,
    string? Description,
    string SchemaVersion,
    JsonElement Definition,
    JsonElement Mapping,
    JsonElement AccessPolicy,
    long ExpectedFormRowVersion,
    long ExpectedDraftRowVersion,
    string ChangedBy,
    Guid? RoomId = null,
    Guid? BaseFolderId = null,
    Guid? DocumentTypeId = null,
    long? DocumentTypeRowVersion = null,
    Guid? WorkflowId = null,
    int? WorkflowVersion = null,
    string? DestinationPattern = null);

public sealed record PublishFormCommand(
    string TenantId,
    Guid FormId,
    long ExpectedFormRowVersion,
    long ExpectedDraftRowVersion,
    string PublicationKeyHash,
    FormAccessMode AccessMode,
    string? Slug,
    DateTimeOffset? AvailableFrom,
    DateTimeOffset? AvailableUntil,
    long? SubmissionLimit,
    string ChangedBy,
    string? PublicationKeyProtected = null);

public sealed record FormPublicationDistribution(Guid PublicationId, Guid FormId,
    FormPublicationStatus Status, FormAccessMode AccessMode, string? Slug,
    DateTimeOffset? AvailableFrom, DateTimeOffset? AvailableUntil, long? SubmissionLimit,
    string? PublicationKeyProtected, DateTimeOffset? LinkRotatedAt, long RowVersion,
    DateTimeOffset UpdatedAt, IReadOnlyList<string> EmbedOrigins, Guid? CustomHostId);

public sealed record RotateFormPublicationKeyCommand(string TenantId, Guid FormId,
    string PublicationKeyHash, string PublicationKeyProtected, long ExpectedRowVersion,
    string ChangedBy);

public sealed record SaveFormEmbedOriginsCommand(string TenantId, Guid FormId,
    IReadOnlyList<string> Origins, long ExpectedRowVersion, string ChangedBy);

public static class FormEmbedPolicy
{
    public static IReadOnlyList<string> NormalizeOrigins(IEnumerable<string> values)
    {
        var result=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var raw in values)
        {
            if(string.IsNullOrWhiteSpace(raw))continue;
            if(raw.Contains('*')||!Uri.TryCreate(raw.Trim(),UriKind.Absolute,out var uri)||
               uri.Scheme is not ("https" or "http")||!string.IsNullOrEmpty(uri.UserInfo)||
               uri.AbsolutePath!="/"||!string.IsNullOrEmpty(uri.Query)||!string.IsNullOrEmpty(uri.Fragment)||
               (uri.Scheme=="http"&&!uri.IsLoopback))
                throw new FormValidationException("EmbedOriginInvalid","Enter exact HTTPS origins only, for example https://portal.example.com. HTTP is limited to local development.");
            result.Add(uri.GetLeftPart(UriPartial.Authority).ToLowerInvariant());
            if(result.Count>20)throw new FormValidationException("EmbedOriginLimitExceeded","A form can allow at most 20 embed origins.");
        }
        return result.Order(StringComparer.Ordinal).ToArray();
    }
}

public sealed record PublishedFormResult(
    FormDefinition Form,
    Guid PublicationId,
    FormPublicationStatus PublicationStatus,
    FormAccessMode AccessMode,
    string? Slug,
    DateTimeOffset? AvailableFrom,
    DateTimeOffset? AvailableUntil,
    long? SubmissionLimit);

public sealed record FormPublishDiagnostic(
    string Severity,
    string Category,
    string Code,
    string Message,
    string? Path = null);

public sealed record FormPublishReview(
    bool CanPublish,
    IReadOnlyList<FormPublishDiagnostic> Diagnostics,
    string? DocumentNamePreview,
    IReadOnlyList<string> DestinationPreview,
    string? DocumentTypeName,
    string? WorkflowName);

public sealed record DuplicateFormCommand(
    string TenantId,
    Guid SourceFormId,
    string FormCode,
    string Name,
    string? Description,
    string ChangedBy);

public sealed record FormTemplateSummary(
    Guid TemplateId,
    string TemplateCode,
    string Name,
    string? Description,
    Guid SourceFormId,
    bool HasPdfTemplate,
    string CreatedBy,
    DateTimeOffset CreatedAt);

public sealed record SaveFormTemplateCommand(
    string TenantId,
    Guid SourceFormId,
    string TemplateCode,
    string Name,
    string? Description,
    long ExpectedFormRowVersion,
    long ExpectedDraftRowVersion,
    string ChangedBy);

public sealed record CreateFormFromTemplateCommand(
    string TenantId,
    Guid TemplateId,
    string FormCode,
    string Name,
    string? Description,
    string ChangedBy);

public sealed record ArchiveFormCommand(
    string TenantId,
    Guid FormId,
    long ExpectedRowVersion,
    string ChangedBy);

public sealed record FormPdfSourceField(
    string Name,
    string Kind,
    int PageNumber,
    decimal X,
    decimal Y,
    decimal Width,
    decimal Height);

public sealed record FormPdfTemplate(
    Guid FormVersionId,
    Guid ObjectId,
    string OriginalFileName,
    string MediaType,
    long SizeBytes,
    string Sha256,
    int PageCount,
    IReadOnlyList<FormPdfSourceField> SourceFields,
    long RowVersion,
    DateTimeOffset UpdatedAt);

public sealed record FormPdfTemplateStorageLocator(
    Guid ObjectId,
    string TenantId,
    string StorageId,
    string ObjectKey,
    string EncryptionKeyId,
    string MediaType,
    string OriginalFileName,
    long PlaintextSizeBytes,
    string PlaintextSha256);

public sealed record SaveFormPdfTemplateCommand(
    string TenantId,
    Guid FormId,
    Guid FormVersionId,
    string OriginalFileName,
    string MediaType,
    int PageCount,
    IReadOnlyList<FormPdfSourceField> SourceFields,
    JsonElement Definition,
    Guid ObjectId,
    string StorageId,
    string ObjectKey,
    long PlaintextSizeBytes,
    long CiphertextSizeBytes,
    string PlaintextSha256,
    string EncryptionAlgorithm,
    string EncryptionKeyId,
    int EncryptionChunkSize,
    string StorageProviderType,
    string StorageDisplayName,
    long ExpectedFormRowVersion,
    long ExpectedDraftRowVersion,
    string ChangedBy);

public sealed record FormPdfTemplateChange(
    FormDefinition Form,
    FormPdfTemplate Template,
    FormPdfTemplateStorageLocator? ReplacedObject);

public sealed class FormNotFoundException(string message) : InvalidOperationException(message);
public sealed class FormConcurrencyException(string message) : InvalidOperationException(message);
public sealed class FormConflictException(string code, string message) : InvalidOperationException(message)
{
    public string Code { get; } = code;
}
public sealed class FormValidationException(string code, string message) : ArgumentException(message)
{
    public string Code { get; } = code;
}
