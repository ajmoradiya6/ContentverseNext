using System.Text.Json;

namespace Contentverse.Modules.Forms;

public sealed record FormInvitationSummary(
    Guid InvitationId, Guid PublicationId, Guid FormVersionId, string RecipientEmail,
    JsonElement Prefill, bool SingleUse, int UseCount, string Status,
    DateTimeOffset ExpiresAt, DateTimeOffset CreatedAt, string CreatedBy);

public sealed record CreateFormInvitationCommand(
    string TenantId, Guid FormId, string RecipientEmail, JsonElement Prefill,
    bool SingleUse, DateTimeOffset ExpiresAt, string CapabilityHash, string ChangedBy,
    string? DeliveryUrl = null);

public sealed record PublicFormInvitation(
    Guid InvitationId, PublicFormPublication Publication, string RecipientEmail,
    JsonElement Prefill, bool SingleUse, DateTimeOffset ExpiresAt);

public sealed record StartInvitedSubmissionCommand(
    string InvitationCapabilityHash, string AccessCapabilityHash,
    string MutationKeyHash, string VerificationCapabilityHash, DateTimeOffset SubmissionExpiresAt,
    DateTimeOffset AccessExpiresAt);

public sealed record StartInvitedSubmissionResult(
    FormSubmissionDraft Submission, PublicFormPublication Publication,
    string RecipientEmail, JsonElement Prefill);

public interface IFormInvitationRepository
{
    ValueTask<IReadOnlyList<FormInvitationSummary>> ListAsync(string tenantId, Guid formId, CancellationToken cancellationToken = default);
    ValueTask<FormInvitationSummary> CreateAsync(CreateFormInvitationCommand command, CancellationToken cancellationToken = default);
    ValueTask<bool> RevokeAsync(string tenantId, Guid formId, Guid invitationId, string changedBy, CancellationToken cancellationToken = default);
    ValueTask<PublicFormInvitation?> FindPublicAsync(string capabilityHash, CancellationToken cancellationToken = default);
    ValueTask<StartInvitedSubmissionResult> StartSubmissionAsync(StartInvitedSubmissionCommand command, CancellationToken cancellationToken = default);
}
