using Contentverse.Api;
using Contentverse.Modules.Marketplace;
using Contentverse.Modules.Workflows;
using Xunit;

namespace Contentverse.Api.Tests;

public sealed class MarketplacePackCatalogTests
{
    [Theory]
    [InlineData("1.0.0", "f54c75dd0702f3015d10593f0bd4b2f38ed8cd32ad916cc5e628f97e4cb8703f")]
    [InlineData("1.1.0", "60171a8c3002eb7bcd83be6eac9255bad15df30d3af03f51d190632abf132e85")]
    [InlineData("1.2.0", "79e00d6186f94b25a602f9b6b7c1d709be4250ec88709def0033bf141071beea")]
    [InlineData("1.2.1", "77f9e94f2b14fb4721d1aab479283bcd827d48a97775cdacacab5be27acdf51a")]
    [InlineData("1.2.2", "c29c3b56075f2d5ed86abe949a5659f0be4e476daab7061431c0ffe480df0901")]
    [InlineData("1.2.3", "f47101236113da3b1654010e98591b95c40dce2c20b19c9995531739b83b1969")]
    [InlineData("1.2.4", "2e07dfc19b0aebac6909739c4793ba45fbd4e6d72fca7d89d9f12869e19f8c57")]
    [InlineData("1.2.5", "bcb41120c01f9d5d9aca871768636585746e6f30c24be22ad84d81d878d92dc6")]
    [InlineData("1.3.0", "7eed2e9ae7e1a59fa9db997910b1e8f9b7399ef7e2e898e4c4d7490123f475bf")]
    public void Published_pack_manifest_identity_is_immutable(string version, string expected)
    {
        var pack = new FirstPartyMarketplacePackCatalog().Find("insurance-claims", version);

        Assert.NotNull(pack);
        Assert.Equal(expected, pack.ManifestSha256);
    }

    [Fact]
    public void Current_claim_pack_requires_every_authoritative_connected_output()
    {
        var pack = new FirstPartyMarketplacePackCatalog().Find("insurance-claims");
        var claims = Assert.Single(pack!.ConnectionSlots,
            value => value.SlotKey == "claims-system");

        Assert.Equal("1.3.0", pack.Version);
        Assert.Equal(22, claims.RequiredOutputMappings.Count);
        Assert.Equal(2, pack.NotificationTemplates.Count);
        Assert.All(claims.RequiredOutputMappings,
            value => Assert.NotNull(value.RequiredBinding));
        Assert.Contains(claims.RequiredOutputMappings, value =>
            value.OperationKey == "insurance.policy.coverage.validate"
            && value.TargetFieldKey == "insurance_coverage_limit");
        Assert.Contains(claims.RequiredOutputMappings, value =>
            value.OperationKey == "insurance.policy.coverage.validate"
            && value.TargetFieldKey == "insurance_deductible");
        Assert.Contains(claims.RequiredOutputMappings, value =>
            value.OperationKey == "insurance.payment.approved.submit"
            && value.TargetFieldKey == "insurance_payment_id");
        Assert.Contains("insurance.claim.financials.get", claims.RequiredOperations);
        Assert.Empty(pack.RoleSlots);
        Assert.Equal(3, pack.AssignmentSlots.Count);
        Assert.All(pack.WorkflowTemplates, template =>
        {
            var block = Assert.Single(template.Graph.Authoring!.Blocks);
            Assert.Equal("collect-documents", block.BlockType);
            Assert.Equal("Collect and validate claim documents", block.Name);
            Assert.Contains(block.NodeIds, id => template.Graph.Nodes.Single(node => node.NodeId == id).NodeType
                == Contentverse.Modules.Workflows.WorkflowNodeType.ValidateEvidence);
            Assert.All(block.NodeIds, id => Assert.Contains(template.Graph.Nodes, node => node.NodeId == id));
            Assert.Contains("maximumCorrectionRounds", block.Configuration.Keys);
            Assert.DoesNotContain(template.Graph.Nodes, node => node.Configuration.ContainsKey("roleSlotKey"));
            Assert.Contains(template.Graph.Nodes, node => node.Configuration.ContainsKey("assignmentSlotKey"));
        });
        Assert.Contains(claims.RequiredOutputMappings, value =>
            value.OperationKey == "insurance.policy.coverage.validate"
            && value.TargetFieldKey == "insurance_coverage_limit_currency"
            && value.RequiredBinding is
            {
                BindingKind: MarketplaceOutputBindingKind.Reduction,
                SourcePath: "/decisions",
                ValuePath: "/limit/currency",
                ReductionOperator: "SingleDistinct",
                EmptyValueJson: "null"
            });
        Assert.Contains(claims.RequiredOutputMappings, value =>
            value.OperationKey == "insurance.claim.financials.get"
            && value.TargetFieldKey == "insurance_previously_paid_amount"
            && value.RequiredBinding is
            {
                BindingKind: MarketplaceOutputBindingKind.Direct,
                SourcePath: "/paid/amount"
            });
        Assert.Contains(claims.RequiredOutputMappings, value =>
            value.TargetFieldKey == "insurance_policy_id"
            && value.RequiredBinding is
            {
                BindingKind: MarketplaceOutputBindingKind.Reduction,
                SourcePath: "/policies",
                ValuePath: "policyId",
                ReductionOperator: "SingleOrDefault",
                EmptyValueJson: "null"
            });

        Assert.All(pack.WorkflowTemplates, template =>
        {
            Assert.Contains(template.Graph.Nodes, node =>
                node.NodeKey == "claim-financials"
                && node.NodeType == Contentverse.Modules.Workflows.WorkflowNodeType.IntegrationAction);
            Assert.Contains(template.Graph.Nodes, node =>
                node.NodeKey == "reconcile-payable"
                && node.NodeType == Contentverse.Modules.Workflows.WorkflowNodeType.SetMetadata
                && node.Configuration.GetValueOrDefault("fieldExpressionJson")?.Contains(
                    "insurance_previously_paid_amount", StringComparison.Ordinal) == true);
            Assert.Contains(template.Graph.Nodes, node =>
                node.NodeKey == "payment-reconciled"
                && node.NodeType == Contentverse.Modules.Workflows.WorkflowNodeType.Decision);
            Assert.Contains(template.Graph.Nodes, node =>
                node.NodeKey == "notify-approved"
                && node.NodeType == Contentverse.Modules.Workflows.WorkflowNodeType.SendEmail
                && node.Configuration.GetValueOrDefault("messageTemplateKey") == "insurance-claim-approved-v1");
            Assert.Contains(template.Graph.Nodes, node =>
                node.NodeKey == "notify-not-approved"
                && node.NodeType == Contentverse.Modules.Workflows.WorkflowNodeType.SendEmail
                && node.Configuration.GetValueOrDefault("messageTemplateKey") == "insurance-claim-not-approved-v1");
            Assert.DoesNotContain(template.Graph.Nodes, node =>
                node.NodeType == Contentverse.Modules.Workflows.WorkflowNodeType.InsuranceClaimDecision);
        });
    }

    [Fact]
    public void Simplified_pack_is_forward_only_and_does_not_change_legacy_assignment_or_canvas_contracts()
    {
        var catalog = new FirstPartyMarketplacePackCatalog();
        var previous = catalog.Find("insurance-claims", "1.2.5");
        var current = catalog.Find("insurance-claims", "1.3.0");

        Assert.NotNull(previous);
        Assert.NotNull(current);
        Assert.Equal(3, previous!.RoleSlots.Count);
        Assert.Empty(previous.AssignmentSlots);
        Assert.All(previous.WorkflowTemplates, template => Assert.Null(template.Graph.Authoring));
        Assert.Empty(current!.RoleSlots);
        Assert.Equal(3, current.AssignmentSlots.Count);
        Assert.All(current.WorkflowTemplates, template => Assert.Single(template.Graph.Authoring!.Blocks));
    }

    [Theory]
    [InlineData("transportation-operations", MarketplacePackCategory.Transportation, "collect-documents")]
    [InlineData("accounts-payable", MarketplacePackCategory.Finance, "multi-person-approval")]
    [InlineData("contract-management", MarketplacePackCategory.Legal, "review-correct")]
    [InlineData("employee-onboarding", MarketplacePackCategory.HumanResources, "collect-information")]
    public void Cross_industry_packs_use_the_same_governed_workflow_contract(
        string packCode, MarketplacePackCategory category, string blockType)
    {
        var pack = new FirstPartyMarketplacePackCatalog().Find(packCode);

        Assert.NotNull(pack);
        Assert.Equal("1.0.0", pack!.Version);
        Assert.Equal(category, pack.Category);
        Assert.Single(pack.DocumentTypes);
        Assert.Empty(pack.RoleSlots);
        Assert.Empty(pack.ConnectionSlots);
        Assert.Equal(["action-owner", "reviewer", "exception-owner"],
            pack.AssignmentSlots.Select(slot => slot.SlotKey));

        var template = Assert.Single(pack.WorkflowTemplates);
        var block = Assert.Single(template.Graph.Authoring!.Blocks);
        Assert.Equal(blockType, block.BlockType);
        Assert.Equal(3, block.NodeIds.Count);
        Assert.All(block.NodeIds, nodeId =>
            Assert.Contains(template.Graph.Nodes, node => node.NodeId == nodeId));
        Assert.DoesNotContain(template.Graph.Nodes,
            node => node.NodeType == WorkflowNodeType.InsuranceClaimDecision);
        Assert.DoesNotContain(template.Graph.Nodes,
            node => node.Configuration.ContainsKey("roleSlotKey"));

        var repeat = Assert.Single(template.Graph.Nodes,
            node => node.NodeType == WorkflowNodeType.RepeatUntil);
        Assert.Equal("3", repeat.Configuration["maximumIterations"]);
        Assert.Equal("P7D", repeat.Configuration["overallDeadline"]);
        Assert.Equal("2", repeat.Configuration["maximumReminders"]);
        Assert.Equal("PerIteration", repeat.Configuration["idempotencyPolicy"]);
        foreach (var route in new[] { "Satisfied", "Repeat", "LimitReached", "TimedOut", "NeedsAttention" })
            Assert.Single(template.Graph.Edges,
                edge => edge.SourceNodeId == repeat.NodeId && edge.Label == route);
    }

    [Theory]
    [InlineData("transportation-operations", "07caa432d3d98e39b845bd14f4fd94f072378a97958f272b9f8d65385ba36a73")]
    [InlineData("accounts-payable", "ba910b5b273e3bed7e794dc13d2f21bafb76a565dd341728e9b8da94180784e8")]
    [InlineData("contract-management", "f3e0d0a9078f3a5ec2d6f35f3c77eb7e1045d3ea1657695411b55a3d08ba4023")]
    [InlineData("employee-onboarding", "dcd82158df1c0a1b0becc2a7b58f9501aff24202d918bf720f7aefaeef3b9469")]
    public void Cross_industry_pack_manifest_identity_is_immutable(string packCode, string expected)
    {
        var pack = new FirstPartyMarketplacePackCatalog().Find(packCode, "1.0.0");

        Assert.NotNull(pack);
        Assert.Equal(expected, pack!.ManifestSha256);
    }

    [Fact]
    public void Transportation_template_instantiation_remaps_repeat_and_block_node_references()
    {
        var pack = new FirstPartyMarketplacePackCatalog().Find("transportation-operations")!;
        var template = Assert.Single(pack.WorkflowTemplates);
        var installation = new MarketplacePackInstallation(Guid.NewGuid(), "tenant-a", pack.PackCode,
            pack.Version, MarketplaceInstallationStatus.Ready, 1, "admin", DateTimeOffset.UtcNow,
            "admin", DateTimeOffset.UtcNow, new Dictionary<string, Guid>(),
            new Dictionary<string, string>
            {
                ["action-owner"] = $"user:{Guid.NewGuid()}",
                ["reviewer"] = $"user:{Guid.NewGuid()}",
                ["exception-owner"] = $"user:{Guid.NewGuid()}"
            }, new Dictionary<string, Guid>());

        var graph = MarketplaceEndpoints.InstantiateGraph(template.Graph, installation);
        var repeat = Assert.Single(graph.Nodes, node => node.NodeType == WorkflowNodeType.RepeatUntil);
        var repeatTarget = Guid.Parse(repeat.Configuration["repeatTargetNodeId"]);
        var repeatEdge = Assert.Single(graph.Edges,
            edge => edge.SourceNodeId == repeat.NodeId && edge.Label == "Repeat");

        Assert.Equal(repeatEdge.TargetNodeId, repeatTarget);
        Assert.DoesNotContain(template.Graph.Nodes, node => node.NodeId == repeatTarget);
        var block = Assert.Single(graph.Authoring!.Blocks);
        Assert.All(block.NodeIds, id => Assert.Contains(graph.Nodes, node => node.NodeId == id));
        Assert.Contains(block.EntryNodeId, block.NodeIds);
        Assert.All(block.ExitNodeIds, id => Assert.Contains(id, block.NodeIds));

        var validation = WorkflowDefinitionValidator.Validate(new(null, "tenant-a",
            template.SuggestedWorkflowCode, template.Name, template.Description,
            WorkflowRoomScope.AllRooms, [], graph, null, "admin"));
        Assert.Empty(validation);
    }
}
