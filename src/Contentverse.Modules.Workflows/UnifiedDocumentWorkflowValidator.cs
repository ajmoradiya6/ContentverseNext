using System.Net.Mail;

using System.Text.Json;

namespace Contentverse.Modules.Workflows;

public static class UnifiedDocumentWorkflowValidator
{
    private static readonly IReadOnlyDictionary<WorkflowEvidenceState, IReadOnlySet<WorkflowEvidenceState>> EvidenceTransitions =
        new Dictionary<WorkflowEvidenceState, IReadOnlySet<WorkflowEvidenceState>>
        {
            [WorkflowEvidenceState.NotRequired] = Set(WorkflowEvidenceState.Required),
            [WorkflowEvidenceState.Required] = Set(WorkflowEvidenceState.Requested, WorkflowEvidenceState.Waived, WorkflowEvidenceState.NotRequired),
            [WorkflowEvidenceState.Requested] = Set(WorkflowEvidenceState.Waiting, WorkflowEvidenceState.Received, WorkflowEvidenceState.Waived),
            [WorkflowEvidenceState.Waiting] = Set(WorkflowEvidenceState.Received, WorkflowEvidenceState.Waived),
            [WorkflowEvidenceState.Received] = Set(WorkflowEvidenceState.AutomatedChecks, WorkflowEvidenceState.NeedsReview, WorkflowEvidenceState.Accepted, WorkflowEvidenceState.Rejected),
            [WorkflowEvidenceState.AutomatedChecks] = Set(WorkflowEvidenceState.NeedsReview, WorkflowEvidenceState.Accepted, WorkflowEvidenceState.Rejected),
            [WorkflowEvidenceState.NeedsReview] = Set(WorkflowEvidenceState.Accepted, WorkflowEvidenceState.Rejected, WorkflowEvidenceState.Waived),
            [WorkflowEvidenceState.Rejected] = Set(WorkflowEvidenceState.CorrectionRequested, WorkflowEvidenceState.Waived, WorkflowEvidenceState.Superseded),
            [WorkflowEvidenceState.CorrectionRequested] = Set(WorkflowEvidenceState.Waiting, WorkflowEvidenceState.Received, WorkflowEvidenceState.Superseded),
            [WorkflowEvidenceState.Accepted] = Set(WorkflowEvidenceState.Superseded),
            [WorkflowEvidenceState.Waived] = Set(WorkflowEvidenceState.Required, WorkflowEvidenceState.Superseded),
            [WorkflowEvidenceState.Superseded] = Set()
        };

    public static void EnsureValid(SaveWorkflowParticipantCommand command)
    {
        Required(command.TenantId, 200, "Tenant is required.");
        if (command.DocumentId == Guid.Empty) Invalid("Document is required.");
        RequiredCode(command.RoleCode, "Participant role code");
        Required(command.RoleName, 160, "Participant role name is required.");
        Required(command.DisplayName, 240, "Participant display name is required.");
        if (command.OrganizationName?.Trim().Length > 240) Invalid("Organization name cannot exceed 240 characters.");
        if (command.LanguageCode?.Trim().Length > 20) Invalid("Language code cannot exceed 20 characters.");
        if (command.TimeZoneId?.Trim().Length > 100) Invalid("Time zone cannot exceed 100 characters.");
        if (command.ContactPoints.Count > 10) Invalid("A participant can have at most 10 contact points.");
        if (command.PreferredChannel != WorkflowCommunicationChannel.None
            && !command.ContactPoints.Any(point => point.IsPrimary && point.Channel == command.PreferredChannel))
            Invalid("The preferred communication channel requires one active primary contact point.");
        if (command.ContactPoints.GroupBy(point => point.Channel).Any(group => group.Count(point => point.IsPrimary) > 1))
            Invalid("A participant can have only one primary contact point for each channel.");
        foreach (var point in command.ContactPoints) ValidateContactPoint(point);
        if (command.ExpectedRowVersion is <= 0) Invalid("Participant row version must be positive.");
        if (command.ParticipantId is null && command.ExpectedRowVersion is not null)
            Invalid("A new participant cannot have a row version.");
        if (command.ParticipantId is not null && command.ExpectedRowVersion is null)
            Invalid("The current participant row version is required.");
    }

    public static void EnsureValid(CreateWorkflowEvidenceRequirementCommand command)
    {
        Required(command.TenantId, 200, "Tenant is required.");
        if (command.DocumentId == Guid.Empty) Invalid("Document is required.");
        RequiredCode(command.RequirementCode, "Evidence requirement code");
        Required(command.Label, 200, "Evidence requirement label is required.");
        if (command.ResponsibleRoleCode is not null) RequiredCode(command.ResponsibleRoleCode, "Responsible role code");
        if (command.MinimumFileCount < 0 || command.MaximumFileCount is < 1 or > 100
            || command.MinimumFileCount > command.MaximumFileCount)
            Invalid("Evidence file counts must form a valid range between zero and 100.");
        if (command.MaximumFileSizeBytes is <= 0) Invalid("Maximum evidence file size must be positive.");
        if (command.AcceptedMediaTypes.Count > 50) Invalid("Configure at most 50 accepted evidence media types.");
        if (command.AcceptedMediaTypes.Any(value => string.IsNullOrWhiteSpace(value) || value.Length > 160 || !value.Contains('/')))
            Invalid("Accepted evidence media types must be valid bounded MIME types.");
        RequiredJson(command.RequirementRuleJson, "Requirement rule");
        RequiredJson(command.DestinationJson, "Evidence destination");
        RequiredJson(command.VerificationPolicyJson, "Verification policy");
        RequiredJson(command.ReminderPolicyJson, "Reminder policy");
        RequiredJson(command.CorrectionPolicyJson, "Correction policy");
    }

    public static void EnsureEvidenceTransition(WorkflowEvidenceState current, WorkflowEvidenceState next, string? reason)
    {
        if (current == next) return; // Idempotent replay.
        if (!EvidenceTransitions.GetValueOrDefault(current, Set()).Contains(next))
            Invalid($"Evidence cannot transition from {current} to {next}.");
        if (next is WorkflowEvidenceState.Rejected or WorkflowEvidenceState.Waived
            && string.IsNullOrWhiteSpace(reason))
            Invalid($"A reason is required when evidence is {next.ToString().ToLowerInvariant()}.");
        if (reason?.Trim().Length > 1_000) Invalid("Evidence decision reason cannot exceed 1000 characters.");
    }

    public static void EnsureValid(CreateWorkflowExternalRequestCommand command)
    {
        Required(command.TenantId, 200, "Tenant is required.");
        if (command.DocumentId == Guid.Empty || command.WorkflowInstanceId == Guid.Empty
            || command.NodeId == Guid.Empty || command.ParticipantId == Guid.Empty)
            Invalid("Document, workflow, node, and participant are required for an external request.");
        if (command.Channel is not (WorkflowCommunicationChannel.Email or WorkflowCommunicationChannel.Sms))
            Invalid("External requests support Email or SMS delivery.");
        if (command.RequestKind == WorkflowExternalRequestKind.Signature)
            Invalid("Use the provider-neutral Request Signature Workflow node for signing.");
        if (command.RequestKind is WorkflowExternalRequestKind.Evidence or WorkflowExternalRequestKind.Correction
            && command.EvidenceRequirementId is null)
            Invalid("Evidence and correction requests must be bound to an evidence requirement.");
        if (command.RequestKind == WorkflowExternalRequestKind.Information
            && command.EvidenceRequirementId is not null)
            Invalid("Information requests cannot be bound to an evidence requirement.");
        if (command.RequestKind == WorkflowExternalRequestKind.Correction
            && command.MaximumCorrectionRounds < 1)
            Invalid("Correction requests require at least one bounded correction round.");
        RequiredCode(command.AllowedAction, "Allowed action");
        Required(command.IdempotencyKey, 200, "External request idempotency key is required.");
        RequiredJson(command.RequestPayloadJson, "External request payload");
        using (var payload = JsonDocument.Parse(command.RequestPayloadJson))
            if (payload.RootElement.ValueKind == JsonValueKind.Object && payload.RootElement.EnumerateObject().Any(property => property.Name.Equals("setupVersion", StringComparison.OrdinalIgnoreCase)))
                Invalid("Configured request snapshots can only be created by the Workflow engine.");
        if (command.MaximumReminders is < 0 or > 20)
            Invalid("Maximum reminders must be between zero and 20.");
        if (command.MaximumCorrectionRounds is < 0 or > 10)
            Invalid("Maximum correction rounds must be between zero and 10.");
        if (command.ExpiresAt <= DateTimeOffset.UtcNow || command.ExpiresAt > DateTimeOffset.UtcNow.AddDays(90))
            Invalid("External request expiry must be within the next 90 days.");
        if (command.DueAt is not null && command.DueAt >= command.ExpiresAt)
            Invalid("External request due date must be earlier than its expiry.");
        if ((command.MaximumReminders > 0) != (command.NextReminderAt is not null))
            Invalid("A positive reminder limit requires the first reminder time, and vice versa.");
        if (command.NextReminderAt is not null && (command.NextReminderAt <= DateTimeOffset.UtcNow
            || command.NextReminderAt >= command.ExpiresAt))
            Invalid("The next reminder must be before expiry and requires a positive reminder limit.");
    }

    public static string NormalizeContactPoint(SaveWorkflowParticipantContactPoint point)
    {
        var value = point.Value.Trim();
        if (point.Channel == WorkflowCommunicationChannel.Email)
            return new MailAddress(value).Address.ToLowerInvariant();
        if (point.Channel == WorkflowCommunicationChannel.Sms)
        {
            var normalized = string.Concat(value.Where(character => char.IsDigit(character) || character == '+'));
            if (!normalized.StartsWith('+') || normalized.Length is < 8 or > 16
                || normalized.Skip(1).Any(character => !char.IsDigit(character)))
                Invalid("SMS contact points must use an E.164 number such as +13125550123.");
            return normalized;
        }
        Invalid("Contact points support only Email or SMS.");
        return string.Empty;
    }

    private static void ValidateContactPoint(SaveWorkflowParticipantContactPoint point)
    {
        Required(point.Label, 80, "Contact point label is required.");
        try { _ = NormalizeContactPoint(point); }
        catch (FormatException) { Invalid("Email contact point is invalid."); }
        if (point.ExpectedRowVersion is <= 0) Invalid("Contact point row version must be positive.");
    }

    private static void RequiredCode(string value, string label)
    {
        Required(value, 80, $"{label} is required.");
        if (value.Trim().Any(character => !(char.IsLetterOrDigit(character) || character is '-' or '_')))
            Invalid($"{label} may contain letters, numbers, hyphens, and underscores only.");
    }

    private static void Required(string? value, int maximum, string message)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Trim().Length > maximum) Invalid(message);
    }

    private static void RequiredJson(string? value, string label)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 20_000) Invalid($"{label} JSON is required and must be bounded.");
        try
        {
            using var document = System.Text.Json.JsonDocument.Parse(value!);
            if (document.RootElement.ValueKind != System.Text.Json.JsonValueKind.Object)
                Invalid($"{label} JSON must be an object.");
        }
        catch (System.Text.Json.JsonException) { Invalid($"{label} JSON is invalid."); }
    }

    private static IReadOnlySet<WorkflowEvidenceState> Set(params WorkflowEvidenceState[] states) => states.ToHashSet();
    private static void Invalid(string message) => throw new UnifiedDocumentWorkflowValidationException(message);
}
