namespace Contentverse.Modules.Repository;

public sealed record RepositoryAccessCertificationCampaign(
    Guid CampaignId, string TenantId, string Name, Guid RoomId, Guid? FolderId,
    string ResourceName, DateTimeOffset StartsAt, DateTimeOffset DueAt, string Status,
    int TotalItems, int PendingItems, int AttestedItems, int ExtendedItems, int RevokedItems,
    DateTimeOffset? CompletedAt, long Version, Guid? TemplateId = null, DateTimeOffset? GeneratedFor = null,
    IReadOnlyList<Guid>? ReviewerUserIds = null, DateTimeOffset? CancelledAt = null, string? CancellationNote = null);

public sealed record RepositoryAccessCertificationTemplate(
    Guid TemplateId, string TenantId, string Name, Guid RoomId, Guid? FolderId,
    string ResourceName, int IntervalMonths, int ReviewWindowDays, DateTimeOffset NextRunAt,
    DateTimeOffset? LastGeneratedAt, bool IsActive, long Version);

public sealed record RepositoryAccessCertificationItem(
    Guid CertificationItemId, Guid CampaignId, string ItemType, Guid SourceId,
    string SubjectType, Guid SubjectId, string SubjectName, string RoleName,
    string SourceResourceName, DateTimeOffset? AccessExpiresAt, string Decision,
    string? DecidedByName, DateTimeOffset? DecidedAt, string? DecisionNote);

public sealed record CreateRepositoryAccessCertificationCommand(
    string TenantId, string Name, Guid RoomId, Guid? FolderId,
    DateTimeOffset StartsAt, DateTimeOffset DueAt, string CreatedBy,
    Guid? TemplateId = null, DateTimeOffset? GeneratedFor = null);

public sealed record SaveRepositoryAccessCertificationTemplateCommand(
    Guid? TemplateId, string TenantId, string Name, Guid RoomId, Guid? FolderId,
    int IntervalMonths, int ReviewWindowDays, DateTimeOffset NextRunAt,
    bool IsActive, long? ExpectedVersion, string UpdatedBy);

public sealed record DecideRepositoryAccessCertificationItemCommand(
    string TenantId, Guid CampaignId, Guid CertificationItemId, string Decision,
    Guid DecidedByUserId, string DecidedBy, string? Note);

public sealed record RepositoryAccessCertificationNotificationCandidate(
    string TenantId, Guid CampaignId, Guid RoomId, Guid? FolderId,
    string Stage, string Title, string Message, bool Urgent, IReadOnlyList<Guid> ReviewerUserIds);

public interface IRepositoryAccessCertificationRepository
{
    ValueTask<IReadOnlyList<RepositoryAccessCertificationCampaign>> ListAsync(
        string tenantId, CancellationToken cancellationToken = default);
    ValueTask<RepositoryAccessCertificationCampaign> CreateAsync(
        CreateRepositoryAccessCertificationCommand command, CancellationToken cancellationToken = default);
    ValueTask<IReadOnlyList<RepositoryAccessCertificationItem>> ListItemsAsync(
        string tenantId, Guid campaignId, CancellationToken cancellationToken = default);
    ValueTask<RepositoryAccessCertificationItem?> DecideItemAsync(
        DecideRepositoryAccessCertificationItemCommand command, CancellationToken cancellationToken = default);
    ValueTask<int> BulkAttestAsync(
        string tenantId, Guid campaignId, IReadOnlyCollection<Guid> itemIds,
        Guid decidedByUserId, string decidedBy, string? note, CancellationToken cancellationToken = default);
    ValueTask<RepositoryAccessCertificationCampaign> SaveReviewersAsync(
        string tenantId, Guid campaignId, IReadOnlyCollection<Guid> reviewerUserIds,
        long expectedVersion, string updatedBy, CancellationToken cancellationToken = default);
    ValueTask<RepositoryAccessCertificationCampaign> CancelAsync(
        string tenantId, Guid campaignId, long expectedVersion, string cancelledBy,
        string note, CancellationToken cancellationToken = default);
    ValueTask<IReadOnlyList<RepositoryAccessCertificationTemplate>> ListTemplatesAsync(
        string tenantId, CancellationToken cancellationToken = default);
    ValueTask<RepositoryAccessCertificationTemplate> SaveTemplateAsync(
        SaveRepositoryAccessCertificationTemplateCommand command, CancellationToken cancellationToken = default);
    ValueTask<int> GenerateDueCampaignsAsync(CancellationToken cancellationToken = default);
    ValueTask<IReadOnlyList<RepositoryAccessCertificationNotificationCandidate>> SweepAsync(
        CancellationToken cancellationToken = default);
}
