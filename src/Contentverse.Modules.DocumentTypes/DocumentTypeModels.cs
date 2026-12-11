namespace Contentverse.Modules.DocumentTypes;

public enum DocumentTypeLifecycleStatus
{
    DraftOnly,
    Active,
    Archived
}

public enum DocumentTypeRoomScope
{
    OrganizationTemplate,
    AllRooms,
    SelectedRooms
}

public enum DocumentMetadataFieldType
{
    Text,
    MultilineText,
    Number,
    Currency,
    Date,
    DateTime,
    Select,
    MultiSelect,
    Checkbox,
    Email,
    User,
    AutoSequence
}

public enum DocumentFieldUniquenessScope
{
    None,
    Tenant,
    Room
}

public sealed record DocumentMetadataFieldDefinition(
    Guid FieldId,
    string FieldKey,
    string Label,
    DocumentMetadataFieldType FieldType,
    int Ordinal,
    bool IsRequired,
    bool IsSearchable,
    bool IsSensitive,
    DocumentFieldUniquenessScope UniquenessScope,
    string? DefaultValue,
    IReadOnlyList<string> Options,
    string? HelpText,
    bool IsRetired);

public sealed record DocumentTypeSummary(
    Guid DocumentTypeId,
    string TypeCode,
    string Name,
    string? Description,
    DocumentTypeLifecycleStatus LifecycleStatus,
    DocumentTypeRoomScope RoomScope,
    int FieldCount,
    int RoomCount,
    DateTimeOffset UpdatedAt);

public sealed record DocumentTypeDefinition(
    Guid DocumentTypeId,
    string TenantId,
    string TypeCode,
    DocumentTypeLifecycleStatus LifecycleStatus,
    long RowVersion,
    string Name,
    string? Description,
    string? IconKey,
    DocumentTypeRoomScope RoomScope,
    string? NamingPattern,
    bool AllowMultipleFiles,
    long? MaximumDocumentSizeBytes,
    Guid? DefaultWorkflowId,
    IReadOnlyList<Guid> RoomIds,
    IReadOnlyList<DocumentMetadataFieldDefinition> Fields,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

public sealed record SaveDocumentMetadataFieldCommand(
    Guid? FieldId,
    string FieldKey,
    string Label,
    DocumentMetadataFieldType FieldType,
    int Ordinal,
    bool IsRequired,
    bool IsSearchable,
    bool IsSensitive,
    DocumentFieldUniquenessScope UniquenessScope,
    string? DefaultValue,
    IReadOnlyList<string>? Options,
    string? HelpText,
    bool IsRetired);

public sealed record SaveDocumentTypeDraftCommand(
    Guid? DocumentTypeId,
    string TenantId,
    string TypeCode,
    string Name,
    string? Description,
    string? IconKey,
    DocumentTypeRoomScope RoomScope,
    string? NamingPattern,
    bool AllowMultipleFiles,
    long? MaximumDocumentSizeBytes,
    Guid? DefaultWorkflowId,
    IReadOnlyList<Guid>? RoomIds,
    IReadOnlyList<SaveDocumentMetadataFieldCommand>? Fields,
    long? ExpectedRowVersion,
    string ChangedBy);

public sealed record DocumentMetadataInput(
    string FieldKey,
    string? ValueJson);

public sealed record ValidatedDocumentMetadataValue(
    Guid FieldId,
    string FieldKey,
    string Label,
    DocumentMetadataFieldType FieldType,
    string? ValueJson,
    bool IsSearchable,
    bool IsSensitive,
    DocumentFieldUniquenessScope UniquenessScope,
    string? NormalizedValue);

public sealed class DocumentTypeConcurrencyException(string message) : InvalidOperationException(message);

public sealed class DocumentTypeNotFoundException(string message) : InvalidOperationException(message);

public sealed class DocumentMetadataValidationException(string message) : ArgumentException(message);

public sealed class DocumentMetadataUniquenessException(string message) : InvalidOperationException(message);
