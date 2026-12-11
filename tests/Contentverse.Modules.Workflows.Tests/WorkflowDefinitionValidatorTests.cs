using Contentverse.Modules.Workflows;

namespace Contentverse.Modules.Workflows.Tests;

public sealed class WorkflowDefinitionValidatorTests
{
    [Fact]
    public void Valid_linear_workflow_has_no_errors()
    {
        var command = Command(
            [Node(Start, "start", WorkflowNodeType.Start), Node(Task, "review", WorkflowNodeType.HumanTask), Node(End, "end", WorkflowNodeType.End)],
            [Edge(Start, Task), Edge(Task, End)]);

        Assert.Empty(WorkflowDefinitionValidator.Validate(command));
    }

    [Fact]
    public void Requires_exactly_one_start_and_an_end()
    {
        var errors = WorkflowDefinitionValidator.Validate(Command(
            [Node(Task, "review", WorkflowNodeType.HumanTask)], []));

        Assert.Contains(errors, error => error.Code == "StartCount");
        Assert.Contains(errors, error => error.Code == "EndRequired");
    }

    [Fact]
    public void Decision_requires_two_conditioned_branches()
    {
        var command = Command(
            [
                Node(Start, "start", WorkflowNodeType.Start),
                Node(Decision, "decision", WorkflowNodeType.Decision),
                Node(End, "approved", WorkflowNodeType.End),
                Node(End2, "rejected", WorkflowNodeType.End)
            ],
            [Edge(Start, Decision), Edge(Decision, End), Edge(Decision, End2, "amount > 1000")]);

        var errors = WorkflowDefinitionValidator.Validate(command);

        Assert.Contains(errors, error => error.Code == "DecisionConditionRequired");
    }

    [Fact]
    public void Insurance_decision_requires_and_accepts_exact_governed_routes()
    {
        var insurance = Node(Decision, "claim-decision", WorkflowNodeType.InsuranceClaimDecision) with
        {
            Configuration = new Dictionary<string, string>
            {
                ["policyCode"] = "claims.standard",
                ["claimIdFieldKey"] = "insurance.claimId",
                ["coverageConfirmedFieldKey"] = "insurance.coverageConfirmed"
            }
        };
        var command = Command(
            [
                Node(Start, "start", WorkflowNodeType.Start), insurance,
                Node(End, "proceed", WorkflowNodeType.End),
                Node(End2, "manual-review", WorkflowNodeType.End),
                Node(InsuranceRejectEnd, "reject", WorkflowNodeType.End)
            ],
            [
                Edge(Start, Decision),
                Edge(Decision, End, label: "Proceed"),
                Edge(Decision, End2, label: "ManualReview"),
                Edge(Decision, InsuranceRejectEnd, label: "Reject")
            ]);

        var errors = WorkflowDefinitionValidator.Validate(command);

        Assert.DoesNotContain(errors, error => error.Code.StartsWith(
            "InsuranceDecision", StringComparison.Ordinal));
        Assert.DoesNotContain(errors, error => error.Code.StartsWith(
            "WorkflowInsuranceDecision", StringComparison.Ordinal));
    }

    [Fact]
    public void Reports_unreachable_nodes_and_missing_path_to_end()
    {
        var command = Command(
            [
                Node(Start, "start", WorkflowNodeType.Start),
                Node(Task, "review", WorkflowNodeType.HumanTask),
                Node(End, "end", WorkflowNodeType.End),
                Node(Orphan, "orphan", WorkflowNodeType.HumanTask)
            ],
            [Edge(Start, Task), Edge(Task, End), Edge(Orphan, Task)]);

        var errors = WorkflowDefinitionValidator.Validate(command);

        Assert.Contains(errors, error => error.Code == "NodeUnreachable" && error.Path.Contains("orphan"));
        Assert.Contains(errors, error => error.Code == "NodeHasNoIncoming" && error.Path.Contains("orphan"));
    }

    [Fact]
    public void Validation_errors_are_deterministically_sorted()
    {
        var errors = WorkflowDefinitionValidator.Validate(Command(
            [Node(Task, "", WorkflowNodeType.HumanTask)], []));

        Assert.Equal(
            errors.OrderBy(error => error.Path, StringComparer.Ordinal)
                .ThenBy(error => error.Code, StringComparer.Ordinal),
            errors);
    }

    [Fact]
    public void Selected_room_scope_requires_at_least_one_room()
    {
        var command = Command(
            [Node(Start, "start", WorkflowNodeType.Start), Node(End, "end", WorkflowNodeType.End)],
            [Edge(Start, End)]) with { RoomScope = WorkflowRoomScope.SelectedRooms };

        Assert.Contains(
            WorkflowDefinitionValidator.Validate(command),
            error => error.Code == "RoomRequired");
    }

    [Fact]
    public void Workflow_code_rejects_integration_unsafe_characters()
    {
        var command = Command(
            [Node(Start, "start", WorkflowNodeType.Start), Node(End, "end", WorkflowNodeType.End)],
            [Edge(Start, End)]) with { WorkflowCode = "approval/report" };

        Assert.Contains(
            WorkflowDefinitionValidator.Validate(command),
            error => error.Code == "InvalidCode");
    }

    [Fact]
    public void Multi_user_sequential_assignment_is_valid()
    {
        var task = Node(Task, "review", WorkflowNodeType.Approval) with
        {
            Configuration = new Dictionary<string, string>
            {
                ["assignmentMode"] = "Users",
                ["participantUserIds"] = $"{Guid.NewGuid()},{Guid.NewGuid()}",
                ["completionRule"] = "Sequential",
                ["rejectionRule"] = "AnyRejects"
            }
        };
        var command = Command(
            [Node(Start, "start", WorkflowNodeType.Start), task, Node(End, "approved", WorkflowNodeType.End), Node(End2, "rejected", WorkflowNodeType.End)],
            [Edge(Start, Task), Edge(Task, End, label: "Approved"), Edge(Task, End2, label: "Rejected")]);

        Assert.Empty(WorkflowDefinitionValidator.Validate(command));
    }

    [Fact]
    public void Assignment_rules_require_their_dependent_values()
    {
        var task = Node(Task, "review", WorkflowNodeType.Approval) with
        {
            Configuration = new Dictionary<string, string>
            {
                ["assignmentMode"] = "Users",
                ["completionRule"] = "Minimum",
                ["minimumCompletions"] = "0",
                ["rejectionRule"] = "MinimumRejects"
            }
        };
        var errors = WorkflowDefinitionValidator.Validate(Command(
            [Node(Start, "start", WorkflowNodeType.Start), task, Node(End, "approved", WorkflowNodeType.End), Node(End2, "rejected", WorkflowNodeType.End)],
            [Edge(Start, Task), Edge(Task, End, label: "Approved"), Edge(Task, End2, label: "Rejected")]));

        Assert.Contains(errors, error => error.Code == "AssignmentUsersRequired");
        Assert.Contains(errors, error => error.Code == "MinimumCompletionsInvalid");
        Assert.Contains(errors, error => error.Code == "MinimumRejectionsInvalid");
    }

    [Fact]
    public void Stable_group_percentage_assignment_is_valid()
    {
        var task = Node(Task, "group-approval", WorkflowNodeType.Approval) with
        {
            Configuration = new Dictionary<string, string>
            {
                ["assignmentMode"] = "Group",
                ["participantGroupId"] = Guid.NewGuid().ToString(),
                ["completionRule"] = "Percentage",
                ["requiredPercentage"] = "60",
                ["rejectionRule"] = "AnyRejects"
            }
        };
        var errors = WorkflowDefinitionValidator.Validate(Command(
            [Node(Start, "start", WorkflowNodeType.Start), task,
                Node(End, "approved", WorkflowNodeType.End), Node(End2, "rejected", WorkflowNodeType.End)],
            [Edge(Start, Task), Edge(Task, End, label: "Approved"), Edge(Task, End2, label: "Rejected")]));

        Assert.Empty(errors);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("100.01")]
    [InlineData("not-a-number")]
    public void Percentage_assignment_rejects_ungoverned_values(string percentage)
    {
        var task = Node(Task, "group-approval", WorkflowNodeType.Approval) with
        {
            Configuration = new Dictionary<string, string>
            {
                ["assignmentMode"] = "Group",
                ["participantGroupId"] = Guid.NewGuid().ToString(),
                ["completionRule"] = "Percentage",
                ["requiredPercentage"] = percentage,
                ["rejectionRule"] = "AnyRejects"
            }
        };
        var errors = WorkflowDefinitionValidator.Validate(Command(
            [Node(Start, "start", WorkflowNodeType.Start), task,
                Node(End, "approved", WorkflowNodeType.End), Node(End2, "rejected", WorkflowNodeType.End)],
            [Edge(Start, Task), Edge(Task, End, label: "Approved"), Edge(Task, End2, label: "Rejected")]));

        Assert.Contains(errors, error => error.Code == "CompletionPercentageInvalid");
    }

    [Fact]
    public void Parallel_branches_must_converge_and_valid_join_passes()
    {
        var join = Node(Join, "join", WorkflowNodeType.ParallelJoin) with
        {
            Configuration = new Dictionary<string, string> { ["joinRule"] = "Everyone" }
        };
        var command = Command(
            [Node(Start, "start", WorkflowNodeType.Start), Node(SplitNode, "split", WorkflowNodeType.ParallelSplit), Node(Task, "review", WorkflowNodeType.HumanTask), Node(Orphan, "notify", WorkflowNodeType.Notification), join, Node(End, "end", WorkflowNodeType.End)],
            [Edge(Start, SplitNode), Edge(SplitNode, Task), Edge(SplitNode, Orphan), Edge(Task, Join), Edge(Orphan, Join), Edge(Join, End)]);

        Assert.Empty(WorkflowDefinitionValidator.Validate(command));
    }

    [Fact]
    public void Parallel_split_without_common_join_is_rejected()
    {
        var command = Command(
            [Node(Start, "start", WorkflowNodeType.Start), Node(SplitNode, "split", WorkflowNodeType.ParallelSplit), Node(Task, "review", WorkflowNodeType.HumanTask), Node(Orphan, "notify", WorkflowNodeType.Notification), Node(End, "end", WorkflowNodeType.End), Node(End2, "end-2", WorkflowNodeType.End)],
            [Edge(Start, SplitNode), Edge(SplitNode, Task), Edge(SplitNode, Orphan), Edge(Task, End), Edge(Orphan, End2)]);

        Assert.Contains(WorkflowDefinitionValidator.Validate(command), error => error.Code == "ParallelJoinRequired");
    }

    [Fact]
    public void Document_automation_requires_safe_configuration()
    {
        var metadata = Node(Task, "set-metadata", WorkflowNodeType.SetMetadata);
        var status = Node(Decision, "change-status", WorkflowNodeType.ChangeDocumentStatus) with
        {
            Configuration = new Dictionary<string, string> { ["documentStatus"] = "Deleted" }
        };
        var command = Command(
            [Node(Start, "start", WorkflowNodeType.Start), metadata, status, Node(End, "end", WorkflowNodeType.End)],
            [Edge(Start, Task), Edge(Task, Decision), Edge(Decision, End)]);

        var errors = WorkflowDefinitionValidator.Validate(command);

        Assert.Contains(errors, error => error.Code == "MetadataFieldRequired");
        Assert.Contains(errors, error => error.Code == "MetadataValueRequired");
        Assert.Contains(errors, error => error.Code == "DocumentStatusInvalid");
    }

    [Fact]
    public void Task_reminder_requires_due_duration()
    {
        var task = Node(Task, "review", WorkflowNodeType.HumanTask) with
        {
            Configuration = new Dictionary<string, string> { ["reminderBefore"] = "PT4H" }
        };
        var command = Command(
            [Node(Start, "start", WorkflowNodeType.Start), task, Node(End, "end", WorkflowNodeType.End)],
            [Edge(Start, Task), Edge(Task, End)]);

        Assert.Contains(WorkflowDefinitionValidator.Validate(command), error => error.Code == "TaskSlaDueRequired");
    }

    [Fact]
    public void Governed_signature_configuration_is_valid()
    {
        var task = Node(Task, "sign", WorkflowNodeType.Approval) with
        {
            Configuration = new Dictionary<string, string>
            {
                ["signatureRequirement"] = "Required",
                ["signatureFieldNames"] = "Approver signature, Approval date"
            }
        };

        Assert.Empty(WorkflowDefinitionValidator.Validate(Command(
            [Node(Start, "start", WorkflowNodeType.Start), task, Node(End, "approved", WorkflowNodeType.End), Node(End2, "rejected", WorkflowNodeType.End)],
            [Edge(Start, Task), Edge(Task, End, label: "Approved"), Edge(Task, End2, label: "Rejected")])));
    }

    [Fact]
    public void Signature_fields_require_governed_signature()
    {
        var task = Node(Task, "sign", WorkflowNodeType.HumanTask) with
        {
            Configuration = new Dictionary<string, string>
            {
                ["signatureRequirement"] = "None",
                ["signatureFieldNames"] = "Signer"
            }
        };

        Assert.Contains(WorkflowDefinitionValidator.Validate(Command(
                [Node(Start, "start", WorkflowNodeType.Start), task, Node(End, "approved", WorkflowNodeType.End), Node(End2, "rejected", WorkflowNodeType.End)],
                [Edge(Start, Task), Edge(Task, End, label: "Approved"), Edge(Task, End2, label: "Rejected")])),
            error => error.Code == "WorkflowSignatureFieldsRequireSignature");
    }

    [Fact]
    public void Signature_field_names_are_unique_ignoring_case()
    {
        var task = Node(Task, "sign", WorkflowNodeType.Approval) with
        {
            Configuration = new Dictionary<string, string>
            {
                ["signatureRequirement"] = "Required",
                ["signatureFieldNames"] = "Approver signature, approver SIGNATURE"
            }
        };

        Assert.Contains(WorkflowDefinitionValidator.Validate(Command(
                [Node(Start, "start", WorkflowNodeType.Start), task, Node(End, "end", WorkflowNodeType.End)],
                [Edge(Start, Task), Edge(Task, End)])),
            error => error.Code == "WorkflowSignatureFieldDuplicate");
    }

    [Fact]
    public void Configured_document_actions_and_sla_are_valid()
    {
        var metadata = Node(Task, "set-metadata", WorkflowNodeType.SetMetadata) with
        {
            Configuration = new Dictionary<string, string> { ["fieldKey"] = "review_status", ["fieldValue"] = "Approved" }
        };
        var approval = Node(Decision, "approval", WorkflowNodeType.Approval) with
        {
            Configuration = new Dictionary<string, string> { ["dueDuration"] = "P1D", ["reminderBefore"] = "PT4H", ["escalationAfter"] = "PT2H" }
        };
        var command = Command(
            [Node(Start, "start", WorkflowNodeType.Start), metadata, approval, Node(End, "approved", WorkflowNodeType.End), Node(End2, "rejected", WorkflowNodeType.End)],
            [Edge(Start, Task), Edge(Task, Decision), Edge(Decision, End, label: "Approved"), Edge(Decision, End2, label: "Rejected")]);

        Assert.Empty(WorkflowDefinitionValidator.Validate(command));
    }

    [Fact]
    public void Legacy_start_configuration_remains_automatic()
    {
        var start = Node(Start, "start", WorkflowNodeType.Start);

        Assert.Equal(WorkflowTriggerMode.Automatic, WorkflowTriggerPolicy.FromGraph(new([start], [])).Mode);
        Assert.Empty(WorkflowDefinitionValidator.Validate(Command(
            [start, Node(End, "end", WorkflowNodeType.End)],
            [Edge(Start, End)])));
    }

    [Fact]
    public void Conditional_start_requires_an_administrator_rule()
    {
        var start = Node(Start, "start", WorkflowNodeType.Start) with
        {
            Configuration = new Dictionary<string, string> { ["triggerMode"] = "Conditional" }
        };

        Assert.Contains(
            WorkflowDefinitionValidator.Validate(Command([start, Node(End, "end", WorkflowNodeType.End)], [Edge(Start, End)])),
            error => error.Code == "WorkflowTriggerConditionRequired");
    }

    [Fact]
    public void Structured_conditional_start_is_valid()
    {
        var start = Node(Start, "start", WorkflowNodeType.Start) with
        {
            Configuration = new Dictionary<string, string>
            {
                ["triggerMode"] = "Conditional",
                ["triggerEvent"] = "DocumentCreated",
                ["triggerCondition"] = """{"version":1,"logic":"And","rules":[{"field":"metadata.amount","operator":"GreaterThan","value":"1000"}],"groups":[]}"""
            }
        };

        Assert.Empty(WorkflowDefinitionValidator.Validate(Command(
            [start, Node(End, "end", WorkflowNodeType.End)],
            [Edge(Start, End)])));
    }

    [Fact]
    public void Manual_start_rejects_unknown_permission_policy()
    {
        var start = Node(Start, "start", WorkflowNodeType.Start) with
        {
            Configuration = new Dictionary<string, string>
            {
                ["triggerMode"] = "Manual",
                ["manualStartPermission"] = "EveryoneOnInternet"
            }
        };

        Assert.Contains(
            WorkflowDefinitionValidator.Validate(Command([start, Node(End, "end", WorkflowNodeType.End)], [Edge(Start, End)])),
            error => error.Code == "WorkflowManualPermissionInvalid");
    }

    [Fact]
    public void Approval_requires_one_explicit_route_for_each_decision()
    {
        var approval = Node(Task, "approval", WorkflowNodeType.Approval);
        var errors = WorkflowDefinitionValidator.Validate(Command(
            [Node(Start, "start", WorkflowNodeType.Start), approval, Node(End, "end", WorkflowNodeType.End)],
            [Edge(Start, Task), Edge(Task, End)]));

        Assert.Contains(errors, error => error.Code == "ApprovalApprovedRouteRequired");
        Assert.Contains(errors, error => error.Code == "ApprovalRejectedRouteRequired");
    }

    [Fact]
    public void Approval_rejects_duplicate_decision_routes()
    {
        var approval = Node(Task, "approval", WorkflowNodeType.Approval);
        var errors = WorkflowDefinitionValidator.Validate(Command(
            [Node(Start, "start", WorkflowNodeType.Start), approval, Node(End, "approved", WorkflowNodeType.End), Node(End2, "rejected", WorkflowNodeType.End), Node(Orphan, "also-rejected", WorkflowNodeType.End)],
            [Edge(Start, Task), Edge(Task, End, label: "Approved"), Edge(Task, End2, label: "Rejected"), Edge(Task, Orphan, label: "Rejected")]));

        Assert.Contains(errors, error => error.Code == "ApprovalRejectedRouteDuplicate");
    }

    [Fact]
    public void End_final_outcome_is_governed()
    {
        var end = Node(End, "end", WorkflowNodeType.End) with
        {
            Configuration = new Dictionary<string, string> { ["finalOutcome"] = "Maybe" }
        };

        Assert.Contains(WorkflowDefinitionValidator.Validate(Command(
                [Node(Start, "start", WorkflowNodeType.Start), end], [Edge(Start, End)])),
            error => error.Code == "WorkflowFinalOutcomeInvalid");
    }

    [Fact]
    public void Request_changes_can_return_to_originator()
    {
        var approval = Node(Task, "approval", WorkflowNodeType.Approval) with
        {
            Configuration = new Dictionary<string, string>
            {
                ["requestChangesEnabled"] = "true",
                ["requestChangesTarget"] = "Originator"
            }
        };

        Assert.Empty(WorkflowDefinitionValidator.Validate(Command(
            [Node(Start, "start", WorkflowNodeType.Start), approval, Node(End, "approved", WorkflowNodeType.End), Node(End2, "rejected", WorkflowNodeType.End)],
            [Edge(Start, Task), Edge(Task, End, label: "Approved"), Edge(Task, End2, label: "Rejected")])));
    }

    [Fact]
    public void Request_changes_node_must_be_an_earlier_task()
    {
        var approval = Node(Task, "approval", WorkflowNodeType.Approval) with
        {
            Configuration = new Dictionary<string, string>
            {
                ["requestChangesEnabled"] = "true",
                ["requestChangesTarget"] = "Node",
                ["requestChangesTargetNodeId"] = End.ToString()
            }
        };
        var errors = WorkflowDefinitionValidator.Validate(Command(
            [Node(Start, "start", WorkflowNodeType.Start), approval, Node(End, "approved", WorkflowNodeType.End), Node(End2, "rejected", WorkflowNodeType.End)],
            [Edge(Start, Task), Edge(Task, End, label: "Approved"), Edge(Task, End2, label: "Rejected")]));

        Assert.Contains(errors, error => error.Code == "RequestChangesNodeInvalid");
    }

    [Fact]
    public void Request_changes_can_return_to_configured_earlier_task()
    {
        var approval = Node(Task, "approval", WorkflowNodeType.Approval) with
        {
            Configuration = new Dictionary<string, string>
            {
                ["requestChangesEnabled"] = "true",
                ["requestChangesTarget"] = "Node",
                ["requestChangesTargetNodeId"] = Decision.ToString()
            }
        };

        Assert.Empty(WorkflowDefinitionValidator.Validate(Command(
            [Node(Start, "start", WorkflowNodeType.Start), Node(Decision, "prepare", WorkflowNodeType.HumanTask), approval, Node(End, "approved", WorkflowNodeType.End), Node(End2, "rejected", WorkflowNodeType.End)],
            [Edge(Start, Decision), Edge(Decision, Task), Edge(Task, End, label: "Approved"), Edge(Task, End2, label: "Rejected")])));
    }

    [Fact]
    public void Automatic_approval_requires_explicit_administrator_confirmation_and_reason()
    {
        var approval = Node(Task, "approval", WorkflowNodeType.Approval) with
        {
            Configuration = new Dictionary<string, string>
            {
                ["dueDuration"] = "P1D",
                ["overdueAfter"] = "PT2H",
                ["overdueAction"] = "AutoApprove"
            }
        };

        var errors = WorkflowDefinitionValidator.Validate(Command(
            [Node(Start, "start", WorkflowNodeType.Start), approval, Node(End, "approved", WorkflowNodeType.End), Node(End2, "rejected", WorkflowNodeType.End)],
            [Edge(Start, Task), Edge(Task, End, label: "Approved"), Edge(Task, End2, label: "Rejected")]));

        Assert.Contains(errors, error => error.Code == "TaskSlaAutomaticDecisionConfirmationRequired");
        Assert.Contains(errors, error => error.Code == "TaskSlaAutomaticDecisionReasonRequired");
    }

    [Fact]
    public void Confirmed_automatic_approval_is_valid()
    {
        var approval = Node(Task, "approval", WorkflowNodeType.Approval) with
        {
            Configuration = new Dictionary<string, string>
            {
                ["dueDuration"] = "P1D",
                ["overdueAfter"] = "PT2H",
                ["overdueAction"] = "AutoApprove",
                ["overdueReason"] = "Contractually authorized timeout decision.",
                ["automaticDecisionConfirmed"] = "true"
            }
        };

        Assert.Empty(WorkflowDefinitionValidator.Validate(Command(
            [Node(Start, "start", WorkflowNodeType.Start), approval, Node(End, "approved", WorkflowNodeType.End), Node(End2, "rejected", WorkflowNodeType.End)],
            [Edge(Start, Task), Edge(Task, End, label: "Approved"), Edge(Task, End2, label: "Rejected")])));
    }

    [Fact]
    public void Automatic_approval_cannot_bypass_a_governed_signature()
    {
        var approval = Node(Task, "approval", WorkflowNodeType.Approval) with
        {
            Configuration = new Dictionary<string, string>
            {
                ["dueDuration"] = "P1D", ["overdueAfter"] = "PT2H",
                ["overdueAction"] = "AutoReject", ["overdueReason"] = "Timeout",
                ["automaticDecisionConfirmed"] = "true", ["signatureRequirement"] = "Required"
            }
        };

        Assert.Contains(WorkflowDefinitionValidator.Validate(Command(
                [Node(Start, "start", WorkflowNodeType.Start), approval, Node(End, "approved", WorkflowNodeType.End), Node(End2, "rejected", WorkflowNodeType.End)],
                [Edge(Start, Task), Edge(Task, End, label: "Approved"), Edge(Task, End2, label: "Rejected")])),
            error => error.Code == "TaskSlaAutomaticDecisionSignatureConflict");
    }

    [Fact]
    public void Overdue_reassignment_requires_a_governed_role()
    {
        var task = Node(Task, "review", WorkflowNodeType.HumanTask) with
        {
            Configuration = new Dictionary<string, string>
            {
                ["dueDuration"] = "P1D", ["overdueAfter"] = "PT1H", ["overdueAction"] = "Reassign"
            }
        };

        Assert.Contains(WorkflowDefinitionValidator.Validate(Command(
                [Node(Start, "start", WorkflowNodeType.Start), task, Node(End, "end", WorkflowNodeType.End)],
                [Edge(Start, Task), Edge(Task, End)])),
            error => error.Code == "TaskSlaReassignmentRoleRequired");
    }

    [Fact]
    public void Confirmed_overdue_termination_is_valid()
    {
        var task = Node(Task, "review", WorkflowNodeType.HumanTask) with
        {
            Configuration = new Dictionary<string, string>
            {
                ["dueDuration"] = "P1D", ["overdueAfter"] = "P2D",
                ["overdueAction"] = "Terminate", ["overdueReason"] = "Retention window expired.",
                ["automaticDecisionConfirmed"] = "true"
            }
        };

        Assert.Empty(WorkflowDefinitionValidator.Validate(Command(
            [Node(Start, "start", WorkflowNodeType.Start), task, Node(End, "end", WorkflowNodeType.End)],
            [Edge(Start, Task), Edge(Task, End)])));
    }

    [Fact]
    public void Task_must_keep_a_completion_action()
    {
        var task = Node(Task, "review", WorkflowNodeType.HumanTask) with
        {
            Configuration = new Dictionary<string, string> { ["allowedActions"] = "Comment" }
        };
        Assert.Contains(WorkflowDefinitionValidator.Validate(Command(
                [Node(Start, "start", WorkflowNodeType.Start), task, Node(End, "end", WorkflowNodeType.End)],
                [Edge(Start, Task), Edge(Task, End)])),
            error => error.Code == "WorkflowCompletionActionRequired");
    }

    [Fact]
    public void Invalid_termination_and_comment_policies_are_rejected()
    {
        var start = Node(Start, "start", WorkflowNodeType.Start) with
        {
            Configuration = new Dictionary<string, string> { ["terminationPolicy"] = "Anyone" }
        };
        var task = Node(Task, "review", WorkflowNodeType.HumanTask) with
        {
            Configuration = new Dictionary<string, string> { ["commentVisibility"] = "PublicInternet" }
        };
        var errors = WorkflowDefinitionValidator.Validate(Command(
            [start, task, Node(End, "end", WorkflowNodeType.End)], [Edge(Start, Task), Edge(Task, End)]));
        Assert.Contains(errors, error => error.Code == "WorkflowTerminationPolicyInvalid");
        Assert.Contains(errors, error => error.Code == "WorkflowCommentVisibilityInvalid");
    }

    [Fact]
    public void External_request_requires_a_role_template_and_bounded_reminders()
    {
        var request = Node(Task, "request-evidence", WorkflowNodeType.ExternalRequest) with
        {
            Configuration = new Dictionary<string, string>
            {
                ["reminderInterval"] = "P2D",
                ["maximumReminders"] = "unlimited"
            }
        };
        var errors = WorkflowDefinitionValidator.Validate(Command(
            [Node(Start, "start", WorkflowNodeType.Start), request, Node(End, "end", WorkflowNodeType.End)],
            [Edge(Start, Task), Edge(Task, End)]));

        Assert.Contains(errors, error => error.Code == "WorkflowParticipantRoleRequired");
        Assert.Contains(errors, error => error.Code == "WorkflowExternalRequestTemplateRequired");
        Assert.Contains(errors, error => error.Path.EndsWith("maximumReminders", StringComparison.Ordinal));
    }

    [Fact]
    public void External_request_accepts_a_bounded_governed_policy()
    {
        var request = Node(Task, "request-evidence", WorkflowNodeType.ExternalRequest) with
        {
            Configuration = new Dictionary<string, string>
            {
                ["participantRoleCode"] = "claimant",
                ["requestTemplateKey"] = "damage-photographs",
                ["dueDuration"] = "P5D",
                ["reminderInterval"] = "P2D",
                ["maximumReminders"] = "3",
                ["maximumCorrectionRounds"] = "2"
            }
        };

        Assert.Empty(WorkflowDefinitionValidator.Validate(Command(
            [Node(Start, "start", WorkflowNodeType.Start), request,
                Node(End, "completed", WorkflowNodeType.End),
                Node(End2, "attention", WorkflowNodeType.End)],
            [Edge(Start, Task), Edge(Task, End, label: "Completed"),
                Edge(Task, End2, label: "NoResponse"),
                new WorkflowEdgeDefinition(Guid.NewGuid(), Task, End2,
                    "DeliveryFailed", "DeliveryFailed")])));
    }

    [Fact]
    public void Correction_request_requires_a_governed_limit_escalation_route()
    {
        var requirement = Node(Decision, "damage-photos", WorkflowNodeType.EvidenceRequirement) with
        {
            Configuration = new Dictionary<string, string>
            {
                ["requirementCode"] = "damage_photos",
                ["requirementLabel"] = "Damage photographs"
            }
        };
        var correction = Node(Task, "correct-damage-photos", WorkflowNodeType.RequestCorrection) with
        {
            Configuration = new Dictionary<string, string>
            {
                ["requirementCode"] = "damage_photos",
                ["maximumCorrectionRounds"] = "2"
            }
        };
        var nodes = new[]
        {
            Node(Start, "start", WorkflowNodeType.Start), requirement, correction,
            Node(End, "completed", WorkflowNodeType.End),
            Node(End2, "attention", WorkflowNodeType.End)
        };
        var routes = new List<WorkflowEdgeDefinition>
        {
            Edge(Start, Decision), Edge(Decision, Task),
            Edge(Task, End, label: "Completed"),
            Edge(Task, End2, label: "NoResponse"),
            Edge(Task, End2, label: "DeliveryFailed")
        };

        Assert.Contains(WorkflowDefinitionValidator.Validate(Command(nodes, routes)),
            error => error.Code == "WorkflowCorrectionLimitRouteRequired");

        routes.Add(Edge(Task, End2, label: "CorrectionLimitReached"));
        Assert.DoesNotContain(WorkflowDefinitionValidator.Validate(Command(nodes, routes)),
            error => error.Code == "WorkflowCorrectionLimitRouteRequired");
    }

    [Fact]
    public void Evidence_validation_requires_explicit_success_review_and_rejection_routes()
    {
        var requirement = Node(SplitNode, "damage-photos", WorkflowNodeType.EvidenceRequirement) with
        {
            Configuration = new Dictionary<string, string>
            {
                ["requirementCode"] = "damage_photos",
                ["requirementLabel"] = "Damage photographs"
            }
        };
        var validation = Node(Task, "validate-evidence", WorkflowNodeType.ValidateEvidence) with
        {
            Configuration = new Dictionary<string, string>
            {
                ["requirementCode"] = "damage_photos",
                ["validationPolicyKey"] = "claims-standard"
            }
        };
        var errors = WorkflowDefinitionValidator.Validate(Command(
            [Node(Start, "start", WorkflowNodeType.Start), validation,
                Node(End, "end", WorkflowNodeType.End)],
            [Edge(Start, Task), Edge(Task, End)]));

        Assert.Contains(errors, error => error.Code == "WorkflowEvidenceAcceptedRouteRequired");
        Assert.Contains(errors, error => error.Code == "WorkflowEvidenceRejectedRouteRequired");
        Assert.Contains(errors, error => error.Code == "WorkflowEvidenceReviewRouteRequired");

        Assert.Empty(WorkflowDefinitionValidator.Validate(Command(
            [Node(Start, "start", WorkflowNodeType.Start), requirement, validation,
                Node(End, "accepted", WorkflowNodeType.End),
                Node(End2, "attention", WorkflowNodeType.End)],
            [Edge(Start, SplitNode), Edge(SplitNode, Task), Edge(Task, End, label: "Accepted"),
                Edge(Task, End2, label: "Rejected"),
                new WorkflowEdgeDefinition(Guid.NewGuid(), Task, End2,
                    "NeedsReview", "NeedsReview")])));
    }

    [Fact]
    public void Evidence_mapping_policy_rejects_implicit_sensitive_permission_and_duplicate_targets()
    {
        var requirement = Node(Task, "invoice", WorkflowNodeType.EvidenceRequirement) with
        {
            Configuration = new Dictionary<string, string>
            {
                ["requirementCode"] = "invoice",
                ["requirementLabel"] = "Invoice",
                ["verificationPolicyJson"] = """
                    {"allowSensitiveFieldMappings":"yes","fieldMappings":{"number":"invoice_number","reference":"invoice_number"}}
                    """
            }
        };
        var errors = WorkflowDefinitionValidator.Validate(Command(
            [Node(Start, "start", WorkflowNodeType.Start), requirement,
                Node(End, "end", WorkflowNodeType.End)],
            [Edge(Start, Task), Edge(Task, End)]));

        Assert.Contains(errors,
            error => error.Code == "WorkflowEvidenceSensitiveMappingPolicyInvalid");
        Assert.Contains(errors,
            error => error.Code == "WorkflowEvidenceFieldMappingTargetDuplicate");
    }

    [Fact]
    public void Evidence_references_must_resolve_to_unique_requirement_definitions()
    {
        var validation = Node(Task, "validate-evidence", WorkflowNodeType.ValidateEvidence) with
        {
            Configuration = new Dictionary<string, string>
            {
                ["requirementCode"] = "missing_evidence",
                ["validationPolicyKey"] = "claims-standard"
            }
        };
        var errors = WorkflowDefinitionValidator.Validate(Command(
            [Node(Start, "start", WorkflowNodeType.Start), validation,
                Node(End, "accepted", WorkflowNodeType.End), Node(End2, "attention", WorkflowNodeType.End)],
            [Edge(Start, Task), Edge(Task, End, label: "Accepted"),
                Edge(Task, End2, condition: "Otherwise", label: "NeedsReview")]));

        Assert.Contains(errors, error => error.Code == "WorkflowEvidenceRequirementReferenceMissing");
    }

    [Fact]
    public void Document_generation_requires_explicit_success_and_failure_routes()
    {
        var generation = Node(Task, "generate-document", WorkflowNodeType.GenerateDocument) with
        {
            Configuration = new Dictionary<string, string>
            {
                ["templateId"] = Guid.NewGuid().ToString(),
                ["destination"] = "DocumentContent"
            }
        };
        var errors = WorkflowDefinitionValidator.Validate(Command(
            [Node(Start, "start", WorkflowNodeType.Start), generation,
                Node(End, "end", WorkflowNodeType.End)],
            [Edge(Start, Task), Edge(Task, End)]));

        Assert.Contains(errors, error => error.Code == "WorkflowGenerationSuccessRouteRequired");
        Assert.Contains(errors, error => error.Code == "WorkflowGenerationFailureRouteRequired");

        Assert.Empty(WorkflowDefinitionValidator.Validate(Command(
            [Node(Start, "start", WorkflowNodeType.Start), generation,
                Node(End, "generated", WorkflowNodeType.End),
                Node(End2, "attention", WorkflowNodeType.End)],
            [Edge(Start, Task), Edge(Task, End, label: "Succeeded"),
                Edge(Task, End2, label: "NeedsResolution")])));
    }

    [Fact]
    public void Participant_nodes_reject_untrusted_sources_and_unbounded_mappings()
    {
        var resolve = Node(Task, "resolve-claimant", WorkflowNodeType.ResolveParticipant) with
        {
            Configuration = new Dictionary<string, string>
            {
                ["participantRoleCode"] = "claimant",
                ["resolutionSource"] = "ArbitrarySql"
            }
        };
        var update = Node(Decision, "update-claimant", WorkflowNodeType.UpdateParticipant) with
        {
            Configuration = new Dictionary<string, string>
            {
                ["participantRoleCode"] = "claimant",
                ["mappingJson"] = "{\"password\":\"metadata.secret\"}"
            }
        };
        var errors = WorkflowDefinitionValidator.Validate(Command(
            [Node(Start, "start", WorkflowNodeType.Start), resolve, update,
                Node(End, "end", WorkflowNodeType.End)],
            [Edge(Start, Task), Edge(Task, Decision), Edge(Decision, End)]));

        Assert.Contains(errors, error => error.Code == "WorkflowParticipantSourceInvalid");
        Assert.Contains(errors, error => error.Code == "WorkflowParticipantMappingInvalid");
    }

    [Fact]
    public void Participant_trust_state_mapping_requires_explicit_confirmation()
    {
        var update = Node(Task, "update-claimant", WorkflowNodeType.UpdateParticipant) with
        {
            Configuration = new Dictionary<string, string>
            {
                ["participantRoleCode"] = "claimant",
                ["mappingJson"] = "{\"consentStatus\":\"literal:Granted\"}"
            }
        };
        var graph = Command(
            [Node(Start, "start", WorkflowNodeType.Start), update,
                Node(End, "end", WorkflowNodeType.End)],
            [Edge(Start, Task), Edge(Task, End)]);

        Assert.Contains(WorkflowDefinitionValidator.Validate(graph), error =>
            error.Code == "WorkflowParticipantTrustMappingConfirmationRequired");

        var confirmed = update with
        {
            Configuration = new Dictionary<string, string>(update.Configuration)
            {
                ["allowTrustStateMappings"] = "true"
            }
        };
        Assert.DoesNotContain(WorkflowDefinitionValidator.Validate(Command(
            [Node(Start, "start", WorkflowNodeType.Start), confirmed,
                Node(End, "end", WorkflowNodeType.End)],
            [Edge(Start, Task), Edge(Task, End)])), error =>
                error.Code.StartsWith("WorkflowParticipantTrustMapping", StringComparison.Ordinal));
    }

    [Fact]
    public void Webhook_node_prohibits_an_arbitrary_definition_url()
    {
        var webhook = Node(Task, "webhook", WorkflowNodeType.WebhookApiCall) with
        {
            Configuration = new Dictionary<string, string>
            {
                ["connectionId"] = Guid.NewGuid().ToString(),
                ["operationKey"] = "create-record",
                ["url"] = "https://example.invalid/arbitrary"
            }
        };
        var errors = WorkflowDefinitionValidator.Validate(Command(
            [Node(Start, "start", WorkflowNodeType.Start), webhook, Node(End, "end", WorkflowNodeType.End)],
            [Edge(Start, Task), Edge(Task, End)]));

        Assert.Contains(errors, error => error.Code == "WorkflowDynamicDestinationProhibited");
    }

    [Fact]
    public void Stage_field_policies_accept_governed_dynamic_behavior()
    {
        var task = Node(Task, "review", WorkflowNodeType.HumanTask) with
        {
            Configuration = new Dictionary<string, string>
            {
                ["stageKey"] = "claims-review",
                ["fieldPoliciesJson"] = """
                    [{"fieldKey":"claim_amount","visible":true,"required":true,"editable":true,
                      "allowedRoles":["ClaimsOfficer"],"validationPattern":"^[0-9]+$"}]
                    """
            }
        };

        Assert.Empty(WorkflowDefinitionValidator.Validate(Command(
            [Node(Start, "start", WorkflowNodeType.Start), task, Node(End, "end", WorkflowNodeType.End)],
            [Edge(Start, Task), Edge(Task, End)])));
        var policy = Assert.Single(WorkflowStageFieldPolicyParser.Parse(task.Configuration["fieldPoliciesJson"]));
        Assert.Equal("claim_amount", policy.FieldKey);
        Assert.Equal(["ClaimsOfficer"], policy.AllowedRoles);
    }

    [Fact]
    public void Stage_field_policies_reject_hidden_required_fields_and_unsafe_keys()
    {
        var task = Node(Task, "review", WorkflowNodeType.HumanTask) with
        {
            Configuration = new Dictionary<string, string>
            {
                ["stageKey"] = "1 invalid stage",
                ["fieldPoliciesJson"] = "[{\"fieldKey\":\"claim_amount\",\"visible\":false,\"required\":true}]"
            }
        };
        var errors = WorkflowDefinitionValidator.Validate(Command(
            [Node(Start, "start", WorkflowNodeType.Start), task, Node(End, "end", WorkflowNodeType.End)],
            [Edge(Start, Task), Edge(Task, End)]));

        Assert.Contains(errors, error => error.Code == "WorkflowStageKeyInvalid");
        Assert.Contains(errors, error => error.Code == "WorkflowStageFieldPolicyInvalid");
    }

    [Fact]
    public void Stage_field_policies_reject_unbounded_validation_messages()
    {
        var json = System.Text.Json.JsonSerializer.Serialize(new[]
        {
            new
            {
                fieldKey = "claim_amount",
                visible = true,
                editable = true,
                validationPattern = "^[0-9]+$",
                validationMessage = new string('x', 501)
            }
        });

        var exception = Assert.Throws<WorkflowStagePolicyException>(() =>
            WorkflowStageFieldPolicyParser.Parse(json));

        Assert.Contains("exceeds 500", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Signature_generated_source_must_reference_a_generate_document_node()
    {
        var signature = Node(Task, "request-signature", WorkflowNodeType.RequestSignature) with
        {
            Configuration = new Dictionary<string, string>
            {
                ["participantRoleCode"] = "claimant",
                ["providerConnectionId"] = Guid.NewGuid().ToString(),
                ["source"] = "GeneratedDocument",
                ["sourceNodeKey"] = "missing-generation"
            }
        };
        var errors = WorkflowDefinitionValidator.Validate(Command(
            [Node(Start, "start", WorkflowNodeType.Start), signature,
                Node(End, "completed", WorkflowNodeType.End),
                Node(End2, "failed", WorkflowNodeType.End)],
            [Edge(Start, Task), Edge(Task, End, label: "Completed"),
                Edge(Task, End2, label: "NeedsResolution")]));

        Assert.Contains(errors, error => error.Code == "WorkflowSignatureGenerationNodeMissing");
    }

    [Fact]
    public void Signature_generated_source_accepts_a_governed_generation_node()
    {
        var generate = Node(Decision, "generate-decision", WorkflowNodeType.GenerateDocument) with
        {
            Configuration = new Dictionary<string, string>
            {
                ["templateId"] = Guid.NewGuid().ToString(),
                ["destination"] = "DecisionDocuments",
                ["outputName"] = "Decision.pdf"
            }
        };
        var signature = Node(Task, "request-signature", WorkflowNodeType.RequestSignature) with
        {
            Configuration = new Dictionary<string, string>
            {
                ["participantRoleCode"] = "claimant",
                ["providerConnectionId"] = Guid.NewGuid().ToString(),
                ["source"] = "GeneratedDocument",
                ["sourceNodeKey"] = "generate-decision"
            }
        };
        var errors = WorkflowDefinitionValidator.Validate(Command(
            [Node(Start, "start", WorkflowNodeType.Start), generate, signature,
                Node(End, "completed", WorkflowNodeType.End),
                Node(End2, "failed", WorkflowNodeType.End)],
            [Edge(Start, Decision), Edge(Decision, Task),
                Edge(Task, End, label: "Completed"),
                Edge(Task, End2, label: "Declined")]));

        Assert.DoesNotContain(errors, error => error.Code.StartsWith(
            "WorkflowSignature", StringComparison.Ordinal));
    }

    [Fact]
    public void Governed_repeat_cycle_is_valid_and_has_bounded_exits()
    {
        var repeat = Node(Decision, "repeat-until-complete", WorkflowNodeType.RepeatUntil) with
        {
            Configuration = new Dictionary<string, string>
            {
                ["successCondition"] = """{"version":1,"logic":"And","rules":[{"field":"workflow.complete","operator":"IsTrue","value":""}],"groups":[]}""",
                ["maximumIterations"] = "3",
                ["overallDeadline"] = "P7D",
                ["maximumReminders"] = "0",
                ["repeatTargetNodeId"] = Task.ToString(),
                ["idempotencyPolicy"] = "PerIteration"
            }
        };
        var errors = WorkflowDefinitionValidator.Validate(Command(
            [Node(Start, "start", WorkflowNodeType.Start), repeat,
                Node(Task, "request-correction", WorkflowNodeType.HumanTask),
                Node(End, "complete", WorkflowNodeType.End), Node(End2, "attention", WorkflowNodeType.End)],
            [Edge(Start, Decision), Edge(Decision, Task, label: "Repeat"), Edge(Task, Decision),
                Edge(Decision, End, label: "Satisfied"),
                Edge(Decision, End2, label: "LimitReached"),
                Edge(Decision, End2, label: "TimedOut"),
                Edge(Decision, End2, label: "NeedsAttention")])) ;

        Assert.DoesNotContain(errors, error => error.Code == "WorkflowCycleUnsupported");
        Assert.DoesNotContain(errors, error => error.Code.StartsWith("WorkflowRepeat", StringComparison.Ordinal));
    }

    [Fact]
    public void Repeat_without_a_governed_limit_is_rejected()
    {
        var repeat = Node(Decision, "repeat-until-complete", WorkflowNodeType.RepeatUntil) with
        {
            Configuration = new Dictionary<string, string>
            {
                ["successCondition"] = "workflow.complete = true",
                ["overallDeadline"] = "P7D",
                ["maximumReminders"] = "0",
                ["repeatTargetNodeId"] = Task.ToString()
            }
        };
        var errors = WorkflowDefinitionValidator.Validate(Command(
            [Node(Start, "start", WorkflowNodeType.Start), repeat,
                Node(Task, "request-correction", WorkflowNodeType.HumanTask),
                Node(End, "complete", WorkflowNodeType.End), Node(End2, "attention", WorkflowNodeType.End)],
            [Edge(Start, Decision), Edge(Decision, Task, label: "Repeat"), Edge(Task, Decision),
                Edge(Decision, End, label: "Satisfied"), Edge(Decision, End2, label: "LimitReached"),
                Edge(Decision, End2, label: "TimedOut"), Edge(Decision, End2, label: "NeedsAttention")])) ;

        Assert.Contains(errors, error => error.Code == "WorkflowRepeatMaximumInvalid");
    }

    [Fact]
    public void Edge_routing_points_are_visual_only_but_bounded()
    {
        var valid = Edge(Start, End) with
        {
            Waypoints = [new(120, 80), new(240, 160)]
        };
        Assert.DoesNotContain(WorkflowDefinitionValidator.Validate(Command(
            [Node(Start, "start", WorkflowNodeType.Start), Node(End, "end", WorkflowNodeType.End)],
            [valid])), error => error.Code.StartsWith("EdgeWaypoint", StringComparison.Ordinal));

        var invalid = Edge(Start, End) with
        {
            Waypoints = Enumerable.Range(0, 9).Select(index =>
                new WorkflowEdgeWaypoint(index == 8 ? 100001 : index, index)).ToArray()
        };
        var errors = WorkflowDefinitionValidator.Validate(Command(
            [Node(Start, "start", WorkflowNodeType.Start), Node(End, "end", WorkflowNodeType.End)],
            [invalid]));

        Assert.Contains(errors, error => error.Code == "EdgeWaypointLimit");
        Assert.Contains(errors, error => error.Code == "EdgeWaypointPositionInvalid");
    }

    private static readonly Guid Start = Guid.Parse("00000000-0000-0000-0000-000000000001");
    private static readonly Guid Task = Guid.Parse("00000000-0000-0000-0000-000000000002");
    private static readonly Guid Decision = Guid.Parse("00000000-0000-0000-0000-000000000003");
    private static readonly Guid End = Guid.Parse("00000000-0000-0000-0000-000000000004");
    private static readonly Guid End2 = Guid.Parse("00000000-0000-0000-0000-000000000005");
    private static readonly Guid Orphan = Guid.Parse("00000000-0000-0000-0000-000000000006");
    private static readonly Guid SplitNode = Guid.Parse("00000000-0000-0000-0000-000000000007");
    private static readonly Guid Join = Guid.Parse("00000000-0000-0000-0000-000000000008");
    private static readonly Guid InsuranceRejectEnd = Guid.Parse("00000000-0000-0000-0000-000000000009");

    private static WorkflowNodeDefinition Node(Guid id, string key, WorkflowNodeType type)
        => new(id, key, key, type, 0, 0, new Dictionary<string, string>());

    private static WorkflowEdgeDefinition Edge(Guid source, Guid target, string? condition = null, string? label = null)
        => new(Guid.NewGuid(), source, target, label, condition);

    private static SaveWorkflowCommand Command(
        IReadOnlyList<WorkflowNodeDefinition> nodes,
        IReadOnlyList<WorkflowEdgeDefinition> edges)
        => new(null, "tenant", "approval", "Approval", null,
            WorkflowRoomScope.AllRooms, [], new(nodes, edges), null, "tester");
}
