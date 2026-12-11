using Contentverse.Modules.Workflows;

namespace Contentverse.Modules.Workflows.Tests;

public sealed class UnifiedDocumentWorkflowValidatorTests
{
    [Fact]
    public void Preferred_channel_requires_a_matching_primary_contact()
    {
        var command = Participant() with { ContactPoints = [] };
        Assert.Throws<UnifiedDocumentWorkflowValidationException>(
            () => UnifiedDocumentWorkflowValidator.EnsureValid(command));
    }

    [Fact]
    public void Participant_accepts_verified_primary_email_and_sms()
    {
        var command = Participant() with
        {
            ContactPoints =
            [
                new(null, WorkflowCommunicationChannel.Email, "Primary", "CLAIMANT@EXAMPLE.COM", true,
                    WorkflowParticipantVerificationStatus.Verified),
                new(null, WorkflowCommunicationChannel.Sms, "Mobile", "+1 (312) 555-0123", true,
                    WorkflowParticipantVerificationStatus.Verified)
            ]
        };
        UnifiedDocumentWorkflowValidator.EnsureValid(command);
        Assert.Equal("claimant@example.com", UnifiedDocumentWorkflowValidator.NormalizeContactPoint(command.ContactPoints[0]));
        Assert.Equal("+13125550123", UnifiedDocumentWorkflowValidator.NormalizeContactPoint(command.ContactPoints[1]));
    }

    [Fact]
    public void Evidence_rejection_requires_a_reason()
        => Assert.Throws<UnifiedDocumentWorkflowValidationException>(() =>
            UnifiedDocumentWorkflowValidator.EnsureEvidenceTransition(
                WorkflowEvidenceState.NeedsReview, WorkflowEvidenceState.Rejected, null));

    [Fact]
    public void Evidence_cannot_skip_from_required_to_accepted()
        => Assert.Throws<UnifiedDocumentWorkflowValidationException>(() =>
            UnifiedDocumentWorkflowValidator.EnsureEvidenceTransition(
                WorkflowEvidenceState.Required, WorkflowEvidenceState.Accepted, "Not reviewed"));

    [Fact]
    public void Evidence_correction_round_can_return_to_waiting()
        => UnifiedDocumentWorkflowValidator.EnsureEvidenceTransition(
            WorkflowEvidenceState.CorrectionRequested, WorkflowEvidenceState.Waiting, null);

    [Fact]
    public void External_capabilities_are_random_and_only_stable_when_hashed()
    {
        var first = WorkflowExternalCapability.Create();
        var second = WorkflowExternalCapability.Create();
        Assert.NotEqual(first.Token, second.Token);
        Assert.Equal(64, first.Hash.Length);
        Assert.Equal(first.Hash, WorkflowExternalCapability.Hash(first.Token));
        Assert.DoesNotContain(first.Token, first.Hash, StringComparison.Ordinal);
    }

    [Fact]
    public void Reminder_limit_and_schedule_must_be_configured_together()
    {
        var command = ExternalRequest() with
        {
            MaximumReminders = 2,
            NextReminderAt = null
        };
        Assert.Throws<UnifiedDocumentWorkflowValidationException>(
            () => UnifiedDocumentWorkflowValidator.EnsureValid(command));
    }

    [Fact]
    public void External_request_accepts_a_bounded_future_reminder_schedule()
        => UnifiedDocumentWorkflowValidator.EnsureValid(ExternalRequest());

    [Fact]
    public void External_signature_must_use_the_provider_neutral_signature_node()
        => Assert.Throws<UnifiedDocumentWorkflowValidationException>(() =>
            UnifiedDocumentWorkflowValidator.EnsureValid(ExternalRequest() with
            {
                RequestKind = WorkflowExternalRequestKind.Signature
            }));

    [Fact]
    public void Evidence_external_request_requires_an_evidence_requirement()
        => Assert.Throws<UnifiedDocumentWorkflowValidationException>(() =>
            UnifiedDocumentWorkflowValidator.EnsureValid(ExternalRequest() with
            {
                RequestKind = WorkflowExternalRequestKind.Evidence
            }));

    private static SaveWorkflowParticipantCommand Participant() => new(
        null, "tenant", Guid.NewGuid(), null, "claimant", "Claimant",
        WorkflowParticipantType.Person, "John Smith", null,
        WorkflowCommunicationChannel.Email, "en-US", "America/Chicago",
        WorkflowParticipantVerificationStatus.Verified,
        WorkflowParticipantConsentStatus.Granted,
        new Dictionary<string, string>(), WorkflowParticipantSource.Employee,
        null, [], null, "tester");

    private static CreateWorkflowExternalRequestCommand ExternalRequest() => new(
        "tenant", Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), null,
        WorkflowExternalRequestKind.Information, WorkflowCommunicationChannel.Email,
        "ProvideInformation", "{}", 2, 1, DateTimeOffset.UtcNow.AddDays(2),
        DateTimeOffset.UtcNow.AddDays(3), DateTimeOffset.UtcNow.AddHours(12),
        "external-idempotency", "tester");
}
