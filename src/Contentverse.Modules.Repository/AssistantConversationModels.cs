namespace Contentverse.Modules.Repository;

public sealed record AssistantConversationMessageRecord(
    string Role,
    string Message,
    string? Kind,
    DateTimeOffset CreatedAt);

public sealed record AssistantConversationReferenceRecord(
    string Kind,
    Guid Id,
    string Name,
    Guid? RoomId = null,
    Guid? ParentId = null,
    int? Ordinal = null,
    int? VersionNumber = null);

public sealed record AssistantConversationSnapshot(
    Guid ConversationId,
    string TenantId,
    string UserId,
    IReadOnlyList<AssistantConversationMessageRecord> Messages,
    IReadOnlyList<AssistantConversationReferenceRecord> References,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

public interface IAssistantConversationRepository
{
    ValueTask<AssistantConversationSnapshot?> FindAsync(
        string tenantId,
        string userId,
        Guid conversationId,
        int maximumMessages = 20,
        int maximumReferences = 100,
        CancellationToken cancellationToken = default);

    ValueTask AppendExchangeAsync(
        string tenantId,
        string userId,
        Guid conversationId,
        AssistantConversationMessageRecord userMessage,
        AssistantConversationMessageRecord assistantMessage,
        IReadOnlyList<AssistantConversationReferenceRecord> references,
        CancellationToken cancellationToken = default);
}
