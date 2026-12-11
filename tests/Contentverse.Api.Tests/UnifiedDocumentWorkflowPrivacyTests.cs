using Contentverse.Modules.Identity;
using Contentverse.Modules.Audit;
using Contentverse.Modules.Workflows;
using Contentverse.Modules.Repository;
using Xunit;

namespace Contentverse.Api.Tests;

public sealed class UnifiedDocumentWorkflowPrivacyTests
{
    [Fact]
    public void Read_only_document_user_does_not_receive_contact_or_source_values()
    {
        var filtered = UnifiedDocumentWorkflowEndpoints.FilterPrivateParticipantData(
            Work(), User(IdentityPermissions.DocumentsView));
        var participant = Assert.Single(filtered.Participants);
        Assert.Empty(participant.ContactPoints);
        Assert.Empty(participant.CommunicationRestrictions);
        Assert.Null(participant.SourceReference);
        var evidence = Assert.Single(filtered.EvidenceRequirements);
        Assert.Equal("{}", evidence.RequirementRuleJson);
        Assert.Equal("{}", evidence.VerificationPolicyJson);
        Assert.Empty(evidence.AcceptedMediaTypes);
        Assert.Null(evidence.MaximumFileSizeBytes);
        Assert.Empty(Assert.Single(evidence.Files).ProcessingResults);
        var communication = Assert.Single(filtered.Communications);
        Assert.Empty(communication.ProviderKey);
        Assert.Empty(communication.TemplateKey);
        Assert.Null(communication.LastErrorCode);
        Assert.False(UnifiedDocumentWorkflowEndpoints.CanManageParticipantData(
            User(IdentityPermissions.DocumentsView)));
    }

    [Fact]
    public void Document_manager_receives_authorized_contact_values()
    {
        var filtered = UnifiedDocumentWorkflowEndpoints.FilterPrivateParticipantData(
            Work(), User(IdentityPermissions.DocumentsManage));
        Assert.Equal("claimant@example.com",
            Assert.Single(Assert.Single(filtered.Participants).ContactPoints).NormalizedValue);
        Assert.Equal("private-analysis",
            Assert.Single(Assert.Single(filtered.EvidenceRequirements).Files).ProcessingResults["result"]);
        Assert.Equal("private-provider", Assert.Single(filtered.Communications).ProviderKey);
        Assert.True(UnifiedDocumentWorkflowEndpoints.CanManageParticipantData(
            User(IdentityPermissions.DocumentsManage)));
    }

    [Fact]
    public void Read_only_document_user_receives_value_safe_activity_metadata()
    {
        var events = new[]
        {
            new AuditEventRecord(Guid.NewGuid(), "worker", "workflow.integration.failed",
                "Document", Guid.NewGuid().ToString(), false, "private provider response",
                new Dictionary<string, string>
                {
                    ["outcome"] = "NeedsResolution",
                    ["errorMessage"] = "private provider response",
                    ["connectionId"] = Guid.NewGuid().ToString()
                }, DateTimeOffset.UtcNow)
        };

        var filtered = Assert.Single(DocumentEndpoints.FilterDocumentActivity(
            events, User(IdentityPermissions.DocumentsView)));

        Assert.Equal("Operation failed.", filtered.FailureReason);
        Assert.Equal("NeedsResolution", filtered.Metadata["outcome"]);
        Assert.DoesNotContain("errorMessage", filtered.Metadata.Keys);
        Assert.DoesNotContain("connectionId", filtered.Metadata.Keys);
    }

    [Fact]
    public void Read_only_nonparticipant_does_not_receive_restricted_completion_or_activity_comments()
    {
        var visibleTask = WorkItem("visible completion", "AllDocumentUsers");
        var restrictedTask = WorkItem("restricted completion", "AdministratorsOnly");
        var details = new WorkflowInstanceDetails(
            new WorkflowInstance(Guid.NewGuid(), "tenant", visibleTask.RoomId,
                visibleTask.DocumentId, "Document", Guid.NewGuid(), Guid.NewGuid(), 1,
                "Review", WorkflowInstanceStatus.Completed, null, null, 1, "initiator",
                DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow),
            [visibleTask, restrictedTask], [], Comments:
            [
                new(Guid.NewGuid(), visibleTask.WorkflowInstanceId, visibleTask.WorkItemId,
                    visibleTask.NodeId, visibleTask.NodeName, 1, "visible activity",
                    "AllDocumentUsers", "participant", DateTimeOffset.UtcNow),
                new(Guid.NewGuid(), restrictedTask.WorkflowInstanceId, restrictedTask.WorkItemId,
                    restrictedTask.NodeId, restrictedTask.NodeName, 1, "restricted activity",
                    "AdministratorsOnly", "administrator", DateTimeOffset.UtcNow)
            ]);

        var filtered = WorkflowRuntimeEndpoints.FilterComments(
            details, User(IdentityPermissions.DocumentsView));

        Assert.Equal("visible completion", filtered.WorkItems[0].Comment);
        Assert.Null(filtered.WorkItems[1].Comment);
        Assert.Equal("visible activity", Assert.Single(filtered.Comments!).CommentText);
    }

    [Fact]
    public void Read_only_document_user_cannot_discover_verified_contact_search_field()
    {
        var fields = new[]
        {
            new AdvancedSearchField(Guid.Empty, "System", "participant.name",
                "Participant Name", "Text", [], "Participants", true),
            new AdvancedSearchField(Guid.Empty, "System", "participant.verifiedContact",
                "Verified Participant Contact", "Text", [], "Participants", true)
        };

        var readerFields = AdvancedSearchEndpoints.FilterPrivateSearchFields(
            fields, User(IdentityPermissions.DocumentsView));
        var managerFields = AdvancedSearchEndpoints.FilterPrivateSearchFields(
            fields, User(IdentityPermissions.DocumentsManage));

        Assert.DoesNotContain(readerFields, field =>
            field.FieldKey == "participant.verifiedContact");
        Assert.Contains(managerFields, field =>
            field.FieldKey == "participant.verifiedContact");

        var privateSearch = new SavedAdvancedSearch(Guid.NewGuid(), "Private contact search",
            new AdvancedSearchCriteria(Guid.NewGuid(), null, null, null, null, null,
                [new("participant.verifiedContact", AdvancedSearchOperator.Equals,
                    "claimant@example.com")]), 1, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);
        Assert.Empty(AdvancedSearchEndpoints.FilterPrivateSavedSearches(
            [privateSearch], User(IdentityPermissions.DocumentsView)));
        Assert.Single(AdvancedSearchEndpoints.FilterPrivateSavedSearches(
            [privateSearch], User(IdentityPermissions.DocumentsManage)));
    }

    private static UnifiedDocumentWorkflowWork Work() => new(null,
        [new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "claimant", "Claimant",
            WorkflowParticipantType.Person, "John Smith", null,
            WorkflowCommunicationChannel.Email, "en-US", "America/Chicago",
            WorkflowParticipantVerificationStatus.Verified,
            WorkflowParticipantConsentStatus.Granted,
            new Dictionary<string, string> { ["quietHours"] = "true" },
            WorkflowParticipantSource.Api, "private-source", true, 1,
            DateTimeOffset.UtcNow, DateTimeOffset.UtcNow,
            [new(Guid.NewGuid(), WorkflowCommunicationChannel.Email, "Primary",
                "claimant@example.com", true,
                WorkflowParticipantVerificationStatus.Verified,
                DateTimeOffset.UtcNow, true, 1)])],
        [Evidence()], [], [Communication()], []);

    private static WorkflowEvidenceRequirement Evidence()
    {
        var requirementId = Guid.NewGuid();
        var documentId = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        return new(requirementId, documentId, null, null, "proof", "Proof",
            null, null, "{\"field\":\"private\"}", 1, 2, ["application/pdf"],
            1_048_576, "{\"folder\":\"private\"}",
            "{\"analysisProfile\":\"private\"}", "{\"interval\":\"P1D\"}",
            "{\"maximumRounds\":1}", WorkflowEvidenceState.NeedsReview,
            null, null, null, null, 1, now, now,
            [new(Guid.NewGuid(), requirementId, documentId, Guid.NewGuid(), Guid.NewGuid(),
                null, WorkflowEvidenceArrivalChannel.ExternalRequest, new string('a', 64),
                "Passed", new Dictionary<string, string> { ["result"] = "private-analysis" },
                "Pending", null, null, null, now)]);
    }

    private static WorkflowCommunicationDelivery Communication()
    {
        var now = DateTimeOffset.UtcNow;
        return new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), null, Guid.NewGuid(),
            WorkflowCommunicationChannel.Email, "private-provider", "private-template",
            WorkflowCommunicationDeliveryState.Failed, 2, "PrivateFailure", now,
            null, null, now, now);
    }

    private static WorkflowWorkItem WorkItem(string comment, string visibility)
    {
        var now = DateTimeOffset.UtcNow;
        return new WorkflowWorkItem(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "Document",
            Guid.NewGuid(), "Review", Guid.NewGuid(), "Approval", WorkflowNodeType.Approval,
            "assigned-user", null, WorkflowWorkItemStatus.Completed, now, null, now,
            "Approved", comment, 1, Guid.NewGuid(), 1, WorkflowTaskQueueState.Review,
            now, now, false, [], false, null, CommentVisibility: visibility);
    }

    private static ApplicationUser User(string permission) => new(
        "user", "tenant", "User", "user@example.com", true,
        new HashSet<string>(), new HashSet<string>(), new HashSet<ExternalIdentity>())
    { Permissions = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { permission } };
}
