using Contentverse.Modules.Workflows;

namespace Contentverse.Modules.Workflows.Tests;

public sealed class WorkflowBulkTaskValidatorTests
{
    [Fact]
    public void Compatible_review_approvals_share_a_stable_key()
    {
        var first = Task();
        var second = Task() with { WorkItemId = Guid.NewGuid(), DocumentId = Guid.NewGuid() };

        var key = WorkflowBulkTaskValidator.EnsureCompatible([first, second], "Approved");

        Assert.Equal(WorkflowBulkTaskValidator.CompatibilityKey(first), key);
    }

    [Fact]
    public void Different_workflow_revision_is_rejected()
    {
        var error = Assert.Throws<WorkflowRuntimeException>(() =>
            WorkflowBulkTaskValidator.EnsureCompatible([Task(), Task() with { WorkItemId = Guid.NewGuid(), WorkflowVersionNumber = 2 }], "Approved"));

        Assert.Equal("BulkTaskIncompatible", error.Code);
    }

    [Fact]
    public void Tasks_must_be_in_review_queue()
    {
        var error = Assert.Throws<WorkflowRuntimeException>(() =>
            WorkflowBulkTaskValidator.EnsureCompatible([Task() with { QueueState = WorkflowTaskQueueState.Opened }], "Approved"));

        Assert.Equal("BulkTaskReviewRequired", error.Code);
    }

    [Fact]
    public void Approval_outcome_is_governed()
    {
        var error = Assert.Throws<WorkflowRuntimeException>(() =>
            WorkflowBulkTaskValidator.EnsureCompatible([Task()], "Maybe"));

        Assert.Equal("ApprovalOutcomeInvalid", error.Code);
    }

    [Fact]
    public void Unsatisfied_governed_signature_is_rejected()
    {
        var error = Assert.Throws<WorkflowRuntimeException>(() =>
            WorkflowBulkTaskValidator.EnsureCompatible([
                Task() with { SignatureRequired = true, SignatureSatisfied = false }
            ], "Approved"));

        Assert.Equal("WorkflowTaskSignatureRequired", error.Code);
    }

    [Fact]
    public void Approval_only_signature_does_not_block_rejection()
    {
        var task = Task() with
        {
            SignatureRequired = true,
            SignatureSatisfied = false,
            SignatureRequiredOutcomes = ["Approved"]
        };

        WorkflowBulkTaskValidator.EnsureCompatible([task], "Rejected", "Not acceptable");
    }

    [Fact]
    public void Rejection_signature_is_enforced_when_configured()
    {
        var error = Assert.Throws<WorkflowRuntimeException>(() =>
            WorkflowBulkTaskValidator.EnsureCompatible([
                Task() with
                {
                    SignatureRequired = true,
                    SignatureSatisfied = false,
                    SignatureRequiredOutcomes = ["Rejected"]
                }
            ], "Rejected", "Not acceptable"));

        Assert.Equal("WorkflowTaskSignatureRequired", error.Code);
    }

    [Fact]
    public void Required_rejection_reason_is_enforced()
    {
        var error = Assert.Throws<WorkflowRuntimeException>(() =>
            WorkflowBulkTaskValidator.EnsureCompatible([
                Task() with { RejectionReasonRequired = true }
            ], "Rejected", " "));

        Assert.Equal("WorkflowRejectionReasonRequired", error.Code);
    }

    [Fact]
    public void Signature_cannot_be_reused_for_another_outcome()
    {
        var error = Assert.Throws<WorkflowRuntimeException>(() =>
            WorkflowBulkTaskValidator.EnsureCompatible([
                Task() with
                {
                    SignatureRequired = true,
                    SignatureSatisfied = true,
                    SignatureRequiredOutcomes = ["Approved", "Rejected"],
                    SignedOutcome = "Approved"
                }
            ], "Rejected", "Not acceptable"));

        Assert.Equal("WorkflowSignedOutcomeMismatch", error.Code);
    }

    [Fact]
    public void Request_changes_must_be_enabled()
    {
        var error = Assert.Throws<WorkflowRuntimeException>(() =>
            WorkflowBulkTaskValidator.EnsureCompatible([Task()], "ChangesRequested", "Correct the totals."));

        Assert.Equal("WorkflowRequestChangesUnavailable", error.Code);
    }

    [Fact]
    public void Request_changes_requires_instructions()
    {
        var error = Assert.Throws<WorkflowRuntimeException>(() =>
            WorkflowBulkTaskValidator.EnsureCompatible([
                Task() with { RequestChangesEnabled = true, RequestChangesTarget = "Originator" }
            ], "ChangesRequested", " "));

        Assert.Equal("WorkflowRequestChangesInstructionsRequired", error.Code);
    }

    [Fact]
    public void Configured_request_changes_is_allowed_with_instructions()
    {
        WorkflowBulkTaskValidator.EnsureCompatible([
            Task() with { RequestChangesEnabled = true, RequestChangesTarget = "Originator" }
        ], "ChangesRequested", "Correct the totals and attach the revised invoice.");
    }

    [Fact]
    public void Resubmission_tasks_accept_only_resubmitted()
    {
        var task = Task() with { NodeType = WorkflowNodeType.HumanTask, WorkItemPurpose = "Resubmission" };
        var error = Assert.Throws<WorkflowRuntimeException>(() =>
            WorkflowBulkTaskValidator.EnsureCompatible([task], "Completed"));
        Assert.Equal("WorkflowResubmissionOutcomeInvalid", error.Code);

        WorkflowBulkTaskValidator.EnsureCompatible([task], "Resubmitted");
    }

    [Fact]
    public void Normal_and_resubmission_tasks_are_not_bulk_compatible()
    {
        var error = Assert.Throws<WorkflowRuntimeException>(() =>
            WorkflowBulkTaskValidator.EnsureCompatible([
                Task(), Task() with { WorkItemId = Guid.NewGuid(), WorkItemPurpose = "Resubmission" }
            ], "Approved"));

        Assert.Equal("BulkTaskIncompatible", error.Code);
    }

    [Fact]
    public void Disabled_approval_action_is_rejected()
    {
        var error = Assert.Throws<WorkflowRuntimeException>(() =>
            WorkflowBulkTaskValidator.EnsureCompatible([
                Task() with { AllowedActions = ["Approved", "Comment"] }
            ], "Rejected"));
        Assert.Equal("WorkflowActionNotAllowed", error.Code);
    }

    private static WorkflowWorkItem Task() => new(
        Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "Invoice.pdf", Guid.NewGuid(),
        "Invoice Approval", Guid.Parse("00000000-0000-0000-0000-000000000010"),
        "Manager approval", WorkflowNodeType.Approval, "user-1", null,
        WorkflowWorkItemStatus.Open, DateTimeOffset.UtcNow, null, null, null, null, 1,
        Guid.Parse("00000000-0000-0000-0000-000000000020"), 1,
        WorkflowTaskQueueState.Review, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow,
        false, Array.Empty<string>(), false, null);
}
