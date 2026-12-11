using Contentverse.Modules.Workflows;

namespace Contentverse.Modules.Workflows.Tests;

public sealed class GuidedWorkflowCompilerTests
{
    [Fact]
    public void Generates_a_normal_valid_approval_workflow_with_plain_language_preview()
    {
        var result = GuidedWorkflowCompiler.Generate(Request(repeat: false));

        Assert.Empty(result.ValidationErrors);
        Assert.Contains(result.Graph.Nodes, node => node.NodeType == WorkflowNodeType.Approval);
        Assert.DoesNotContain(result.Graph.Nodes, node => node.NodeType == WorkflowNodeType.InsuranceClaimDecision);
        Assert.Contains("Ask for approval", result.PlainLanguageSummary);
        Assert.Single(result.Graph.Authoring!.Blocks);
    }

    [Fact]
    public void Generates_a_governed_correction_cycle_without_duplicate_nodes()
    {
        var result = GuidedWorkflowCompiler.Generate(Request(repeat: true));

        Assert.Empty(result.ValidationErrors);
        var condition = Assert.Single(result.Graph.Nodes, node => node.NodeType == WorkflowNodeType.RepeatUntil);
        Assert.Equal("Is the collected work accepted?", condition.Name);
        Assert.Single(result.Graph.Nodes, node => node.NodeKey == "collect-and-validate");
        var review = Assert.Single(result.Graph.Nodes, node => node.NodeKey == "approval");
        Assert.Contains(result.Graph.Edges, edge => edge.SourceNodeId == review.NodeId
            && edge.TargetNodeId == condition.NodeId);
        Assert.Single(result.Graph.Nodes, node => node.NodeId == condition.NodeId);
        Assert.Contains("repeat up to 3 times", result.PlainLanguageSummary);
    }

    [Fact]
    public void Generates_from_a_tenant_owned_reusable_block_as_normal_nodes()
    {
        var node = new WorkflowNodeDefinition(Guid.NewGuid(), "collect-documents", "Collect documents",
            WorkflowNodeType.HumanTask, 20, 30,
            new Dictionary<string, string> { ["assignmentMode"] = "Initiator", ["completionRule"] = "AnyOne" });
        var template = new WorkflowBlockTemplate(Guid.NewGuid(), "tenant", "collect-documents",
            "Collect documents", null, 1, new([node], [], node.NodeId, [node.NodeId]),
            "tester", DateTimeOffset.UtcNow);

        var result = GuidedWorkflowCompiler.Generate(Request(repeat: false) with
        {
            ReusableBlockTemplateId = template.TemplateId,
            CollectionDescription = template.Name
        }, template);

        Assert.Empty(result.ValidationErrors);
        Assert.Contains(result.Graph.Nodes, value => value.NodeKey == "collect-documents");
        Assert.Equal($"tenant-template:{template.TemplateId}", Assert.Single(result.Graph.Authoring!.Blocks).BlockType);
    }

    [Fact]
    public void Regeneration_preserves_an_explicit_customer_edit_to_a_generated_step()
    {
        var original = GuidedWorkflowCompiler.Generate(Request(repeat: false));
        var collect = Assert.Single(original.Graph.Nodes, node => node.NodeKey == "collect-and-validate");
        var edited = original.Graph with
        {
            Nodes = original.Graph.Nodes.Select(node => node.NodeId == collect.NodeId
                ? node with { Name = "Customer-specific review", PositionY = 456 }
                : node).ToArray()
        };

        var regenerated = GuidedWorkflowCompiler.Regenerate(Request(repeat: false) with
        {
            CompletionDescription = "Mark the document as approved"
        }, edited);

        var preserved = Assert.Single(regenerated.Graph.Nodes, node => node.NodeKey == "collect-and-validate");
        Assert.Equal("Customer-specific review", preserved.Name);
        Assert.Equal(456, preserved.PositionY);
        Assert.Contains(regenerated.Graph.Nodes, node => node.NodeKey == "complete" && node.Name == "Mark the document as approved");
    }

    [Fact]
    public void Selected_integration_is_a_governed_node_with_success_and_attention_routes()
    {
        var result = GuidedWorkflowCompiler.Generate(Request(repeat: false) with
        {
            ApprovalRequired = false,
            IntegrationConnectionId = Guid.NewGuid(),
            IntegrationOperationKey = "business.record.sync",
            IntegrationDescription = "Business system"
        });

        Assert.Empty(result.ValidationErrors);
        var integration = Assert.Single(result.Graph.Nodes, node => node.NodeType == WorkflowNodeType.IntegrationAction);
        Assert.Contains(result.Graph.Edges, edge => edge.SourceNodeId == integration.NodeId && edge.Label == "Succeeded");
        Assert.Contains(result.Graph.Edges, edge => edge.SourceNodeId == integration.NodeId && edge.Label == "NeedsResolution");
    }

    [Fact]
    public void Regeneration_preserves_requirement_ids_and_remaps_stage_references()
    {
        var initial = GuidedWorkflowCompiler.Generate(Request(repeat: false));
        var stage = initial.Graph.Nodes.Single(node => node.NodeKey == "approval");
        var item = new WorkflowRequirementDefinition(Guid.NewGuid(), "Confirm the address", WorkflowRequirementKind.Confirmation, true, WorkflowRequirementCompletion.Accepted);
        var list = new WorkflowRequirementList(Guid.NewGuid(), "Review details", [item], stage.NodeId);
        var existing = initial.Graph with { Requirements = new(1, [list], [new(stage.NodeId, list.ListId, [item.RequirementId], WorkflowRequirementBindingPurpose.Review)]) };
        var regenerated = GuidedWorkflowCompiler.Regenerate(Request(repeat: false), existing);
        Assert.Empty(regenerated.ValidationErrors);
        var restored = Assert.Single(regenerated.Graph.Requirements!.Lists);
        Assert.Equal(list.ListId, restored.ListId);
        Assert.Equal(item.RequirementId, Assert.Single(restored.Items).RequirementId);
        var newStage = regenerated.Graph.Nodes.Single(node => node.NodeKey == "approval").NodeId;
        Assert.Equal(newStage, restored.BeforeNodeId);
        Assert.Equal(newStage, Assert.Single(regenerated.Graph.Requirements.Bindings).NodeId);
        Assert.Equal(stage.NodeId, existing.Requirements!.Lists[0].BeforeNodeId);
    }

    [Fact]
    public void Regeneration_without_authoring_metadata_does_not_drop_requirements()
    {
        var initial = GuidedWorkflowCompiler.Generate(Request(repeat: false));
        var requirements = new WorkflowRequirementsDefinition(1, [new(Guid.NewGuid(), "Details", [new(Guid.NewGuid(), "Question", WorkflowRequirementKind.Answer, true, WorkflowRequirementCompletion.Submitted)])], []);
        var regenerated = GuidedWorkflowCompiler.Regenerate(Request(repeat: false), initial.Graph with { Authoring = null, Requirements = requirements });
        Assert.Equal(requirements, regenerated.Graph.Requirements);
    }

    private static GuidedWorkflowGenerationRequest Request(bool repeat) => new(
        1, "General review", "a business document is created",
        "Collect and validate the required information", "Initiator", [], null,
        "AnyOne", null, null, true, repeat, 3, "P7D", null, null, 0, null,
        "Mark the work as complete");
}
