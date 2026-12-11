using Contentverse.Api;
using Contentverse.Modules.Identity;
using Xunit;

namespace Contentverse.Api.Tests;

public sealed class AssistantRoutingTests
{
    [Fact]
    public void Governed_actions_are_schema_bound_and_permission_filtered()
    {
        var registry = new AssistantToolRegistry();
        var administrator = UserWithPermissions(IdentityPermissions.TenantAdmin);
        var tool = Assert.Single(registry.AvailableFor(administrator), value =>
            value.Name == AssistantActionService.CreateWorkflowTool);
        Assert.True(tool.MutatesState);
        Assert.NotNull(tool.InputSchema);
    }

    [Fact]
    public void Workflow_name_reply_continues_pending_create_action()
    {
        var history = new[]
        {
            new AssistantHistoryItem("user", "Create a workflow with start and end"),
            new AssistantHistoryItem("assistant", "What should I name the workflow?",
                "ActionClarification:actions.create_workflow_draft:name")
        };

        var pending = AssistantActionService.PendingFrom(history);
        Assert.NotNull(pending);
        Assert.Equal(AssistantActionService.CreateWorkflowTool, pending.ToolName);
        Assert.Equal(["name"], pending.MissingArguments);
    }

    [Fact]
    public void Selected_file_context_does_not_override_model_planned_action()
    {
        var file = new AssistantReference("File", Guid.NewGuid(), "invoice.pdf", Guid.NewGuid(), Guid.NewGuid());
        var arguments = System.Text.Json.JsonSerializer.SerializeToElement(new
            { name = "Approval workflow", template = "StartEnd" });
        var action = new AssistantIntentPlan("Mutation", "Workflow", "Approval workflow", null, false, 1,
            AssistantActionService.CreateWorkflowTool, arguments);

        var constrained = AssistantEndpoints.ApplyConversationConstraints(action, "build it", [], [file], file);

        Assert.Equal(AssistantActionService.CreateWorkflowTool, constrained.ToolName);
        Assert.Equal("Approval workflow", constrained.ToolArguments!.Value.GetProperty("name").GetString());
    }

    [Fact]
    public void Personal_todo_question_cannot_be_routed_to_stale_folder_contents()
    {
        var staleFolderPlan = new AssistantIntentPlan("ListContents", "Folder", "asd3", 0, false, .91,
            "repository.list_folder_contents");

        var result = AssistantEndpoints.ApplyQuestionConstraints(staleFolderPlan,
            "How many documents are in my to-do list?",
            new AssistantContextRequest("/documents", "Documents"));

        Assert.Equal("TaskQuery", result.Intent);
        Assert.Equal("Task", result.TargetKind);
        Assert.Equal("tasks.list_mine", result.ToolName);
        Assert.Null(result.ReferenceIndex);
    }

    [Fact]
    public void Governed_action_is_not_replaced_by_task_page_context()
    {
        var action = new AssistantIntentPlan("Mutation", "Workflow", null, null, false, 1,
            AssistantActionService.CreateWorkflowTool,
            System.Text.Json.JsonSerializer.SerializeToElement(new { name = "New flow", template = "StartEnd" }));

        var result = AssistantEndpoints.ApplyQuestionConstraints(action,
            "Create a workflow named New flow", new AssistantContextRequest("/tasks", "MyTasks"));

        Assert.Equal(AssistantActionService.CreateWorkflowTool, result.ToolName);
    }

    [Fact]
    public void Independent_task_turn_discards_previous_repository_memory()
    {
        var folder = new AssistantReference("Folder", Guid.NewGuid(), "asd3", Guid.NewGuid());
        var document = new AssistantReference("Document", Guid.NewGuid(), "landscap.pdf", folder.RoomId, folder.Id);
        var plan = new AssistantIntentPlan("TaskQuery", "Task", null, null, false, .98,
            "tasks.list_mine", Domain: "Tasks", UsesConversationContext: false);

        var turn = AssistantEndpoints.PrepareTurn(plan, [folder, document], null);

        Assert.Empty(turn.References);
        Assert.Equal("Tasks", turn.Plan.Domain);
        Assert.Equal("tasks.list_mine", turn.Plan.ToolName);
    }

    [Fact]
    public void Document_follow_up_receives_only_document_domain_memory()
    {
        var folder = new AssistantReference("Folder", Guid.NewGuid(), "asd3", Guid.NewGuid());
        var document = new AssistantReference("Document", Guid.NewGuid(), "landscap.pdf", folder.RoomId, folder.Id);
        var file = new AssistantReference("File", Guid.NewGuid(), "aaa.pdf", folder.RoomId, document.Id);
        var workflow = new AssistantReference("Workflow", Guid.NewGuid(), "Approval");
        var plan = new AssistantIntentPlan("FileDetails", "File", null, 2, false, .95,
            "repository.get_file", Domain: "Document", UsesConversationContext: true);

        var turn = AssistantEndpoints.PrepareTurn(plan, [folder, workflow, file, document], null);

        Assert.Equal(["File", "Document"], turn.References.Select(value => value.Kind));
        Assert.Equal(file.Id, turn.SelectedReference?.Id);
        Assert.Equal(0, turn.Plan.ReferenceIndex);
    }

    [Fact]
    public void Incompatible_cross_domain_tool_is_replaced_before_execution()
    {
        var plan = new AssistantIntentPlan("WorkflowQuery", "Workflow", null, null, false, .8,
            "repository.list_folder_contents", Domain: "Workflow", UsesConversationContext: false);

        var turn = AssistantEndpoints.PrepareTurn(plan, [], null);

        Assert.Equal("workflows.list_definitions", turn.Plan.ToolName);
    }

    [Fact]
    public void Mcp_version_tool_uses_open_document_identity_not_model_supplied_identity()
    {
        var documentId = Guid.NewGuid();
        var plan = new AssistantIntentPlan("DocumentDetails", "Document", "invoice220", null, false, 0.9,
            "repository.list_document_versions");
        var invocation = AssistantEndpoints.BuildMcpInvocation(plan,
            new AssistantContextRequest("/documents/1", "EntireDocument", documentId), [], null,
            "compare its last two versions");
        Assert.NotNull(invocation);
        Assert.Equal("repository.list_document_versions", invocation.Value.Name);
        Assert.Equal(documentId, invocation.Value.Arguments.GetProperty("documentId").GetGuid());
    }

    [Fact]
    public void Generic_workflow_count_does_not_use_the_question_as_a_name_filter()
    {
        var plan = new AssistantIntentPlan("WorkflowQuery", "Workflow", null, null, false, 0.9,
            "workflows.list_definitions");
        var invocation = AssistantEndpoints.BuildMcpInvocation(plan,
            new AssistantContextRequest("/documents", "Documents"), [], null,
            "how many workflows do we have?");
        Assert.NotNull(invocation);
        Assert.False(invocation.Value.Arguments.TryGetProperty("query", out _));
    }

    [Fact]
    public void Named_workflow_question_keeps_only_the_resolved_workflow_name_as_filter()
    {
        var plan = new AssistantIntentPlan("WorkflowQuery", "Workflow", "zx", null, false, 0.9,
            "workflows.list_definitions");
        var invocation = AssistantEndpoints.BuildMcpInvocation(plan,
            new AssistantContextRequest("/workflows", "WorkflowDesigner"), [], null,
            "what is zx workflow?");
        Assert.Equal("zx", invocation!.Value.Arguments.GetProperty("query").GetString());
    }

    [Theory]
    [InlineData("summarise 4th file", 4)]
    [InlineData("summarize file 4", 4)]
    [InlineData("summarise 4th page of current document", 4)]
    public void Requested_document_file_ordinal_is_extracted(string message, int expected)
    {
        var context = new AssistantContextRequest("/documents/1", "CurrentFile", Guid.NewGuid());
        Assert.Equal(expected, AssistantEndpoints.ExtractRequestedFileOrdinal(message, context));
    }

    [Theory]
    [InlineData("summarize first page of aaa.pdf", 1, 1)]
    [InlineData("summarize page 2", 2, 2)]
    [InlineData("summarize pages 1-3", 1, 3)]
    [InlineData("summarize pages 2 through 4", 2, 4)]
    public void Requested_page_selection_is_extracted(string message, int first, int last)
    {
        var pages = AssistantEndpoints.ExtractRequestedPages(message);
        Assert.NotNull(pages);
        Assert.Equal(first, pages![0]);
        Assert.Equal(last, pages[^1]);
    }

    [Theory]
    [InlineData("do we have anything in asd3", "asd3")]
    [InlineData("what is inside asd3 folder?", "asd3")]
    [InlineData("tell me about Finance / asd3", "asd3")]
    public void ContainsName_finds_entities_without_routing_keywords(string message, string entityName)
    {
        Assert.True(AssistantEndpoints.ContainsName(message, entityName));
    }

    [Theory]
    [InlineData("where is aaa.pdf is located?", "aaa.pdf")]
    [InlineData("tell me about this file - aaa.pdf", "aaa.pdf")]
    [InlineData("summarize Sample (2).pdf", "Sample (2).pdf")]
    [InlineData("summarise aaa.pdf", "aaa.pdf")]
    [InlineData("landscap.pdf in landscap.pdf (file version 1)", "landscap.pdf")]
    public void ExtractFileName_handles_natural_follow_ups(string message, string expected)
    {
        Assert.Equal(expected, AssistantEndpoints.ExtractFileName(message));
    }

    [Fact]
    public void EditDistance_accepts_small_typo_but_rejects_unrelated_name()
    {
        Assert.Equal(1, AssistantEndpoints.EditDistance("landscape.pdf", "landscap.pdf"));
        Assert.True(AssistantEndpoints.EditDistance("landscape.pdf", "invoice.pdf") > 2);
    }

    [Theory]
    [InlineData("what is that document")]
    [InlineData("give me more information about that document")]
    [InlineData("what does this document contain?")]
    public void Fallback_plan_resolves_document_pronoun_to_document_reference(string message)
    {
        var folder = new AssistantReference("Folder", Guid.NewGuid(), "asd3", Guid.NewGuid());
        var document = new AssistantReference("Document", Guid.NewGuid(), "landscap.pdf", folder.RoomId, folder.Id);

        var plan = AssistantEndpoints.BuildFallbackPlan(message,
            new AssistantContextRequest("/documents", "Documents"), [folder, document], null);

        Assert.Equal("DocumentDetails", plan.Intent);
        Assert.Equal("Document", plan.TargetKind);
        Assert.Equal(1, plan.ReferenceIndex);
    }

    [Fact]
    public void Fallback_plan_understands_named_container_without_screen_context()
    {
        var plan = AssistantEndpoints.BuildFallbackPlan("what is inside asd3?",
            new AssistantContextRequest("/tasks", "MyTasks"), [], null);

        Assert.Equal("ListContents", plan.Intent);
        Assert.Equal("Auto", plan.TargetKind);
        Assert.Equal("asd3", plan.EntityName);
    }

    [Fact]
    public void Tool_registry_exposes_repository_tools_only_to_document_viewers()
    {
        var registry = new AssistantToolRegistry();
        var viewer = UserWithPermissions(IdentityPermissions.DocumentsView);
        var basicUser = UserWithPermissions();

        Assert.Contains(registry.AvailableFor(viewer), value => value.Name == "repository.list_contents");
        Assert.DoesNotContain(registry.AvailableFor(basicUser), value =>
            value.Name.StartsWith("repository.", StringComparison.Ordinal));
        Assert.Contains(registry.AvailableFor(basicUser), value => value.Name == "tasks.list_mine");
    }

    [Theory]
    [InlineData("ListContents", "repository.list_contents")]
    [InlineData("DocumentDetails", "repository.get_document")]
    [InlineData("FileDetails", "repository.get_file")]
    [InlineData("SummarizeFile", "repository.analyze_file")]
    public void Repository_intents_map_to_governed_tools(string intent, string expectedTool)
    {
        Assert.Equal(expectedTool,
            AssistantEndpoints.RepositoryToolFor(new AssistantIntentPlan(intent, "Auto", null, null, false, 1)));
    }

    [Fact]
    public void Pending_file_selection_overrides_incorrect_document_plan()
    {
        var parent = new AssistantReference("Document", Guid.NewGuid(), "landscap.pdf", Guid.NewGuid());
        var file = new AssistantReference("File", Guid.NewGuid(), "aaa.pdf", parent.RoomId, parent.Id, 5, 1);
        var history = new AssistantHistoryItem[]
        {
            new("assistant", "It contains 8 files. Tell me which file you want summarized.", "Document")
        };
        var incorrectModelPlan = new AssistantIntentPlan(
            "DocumentDetails", "Document", "landscap.pdf", 0, false, 0.9, "repository.get_document");

        var result = AssistantEndpoints.ApplyConversationConstraints(
            incorrectModelPlan, "aaa.pdf", history, [parent, file], null);

        Assert.Equal("SummarizeFile", result.Intent);
        Assert.Equal("File", result.TargetKind);
        Assert.Equal("aaa.pdf", result.EntityName);
        Assert.Equal(1, result.ReferenceIndex);
        Assert.True(result.NeedsContentAnalysis);
        Assert.Equal("repository.analyze_file", result.ToolName);
    }

    [Fact]
    public void Pending_duplicate_filename_keeps_file_intent_without_guessing_identity()
    {
        var first = new AssistantReference("File", Guid.NewGuid(), "landscap.pdf", Guid.NewGuid(), Guid.NewGuid(), 0, 1);
        var second = new AssistantReference("File", Guid.NewGuid(), "landscap.pdf", first.RoomId, first.ParentId, 1, 1);
        var history = new AssistantHistoryItem[]
        {
            new("assistant", "Tell me which file you want summarized.", "Document")
        };

        var result = AssistantEndpoints.ApplyConversationConstraints(
            new("DocumentDetails", "Document", null, 0, false, 0.8),
            "landscap.pdf", history, [first, second], null);

        Assert.Equal("SummarizeFile", result.Intent);
        Assert.Equal("File", result.TargetKind);
        Assert.Null(result.ReferenceIndex);
    }

    [Fact]
    public void Selected_file_detail_choice_does_not_force_content_analysis()
    {
        var file = new AssistantReference("File", Guid.NewGuid(), "aaa.pdf", Guid.NewGuid(), Guid.NewGuid(), 0, 1);

        var result = AssistantEndpoints.ApplyConversationConstraints(
            new("FileDetails", "File", "aaa.pdf", 0, false, 1, "repository.get_file"),
            "Tell me about selected file aaa.pdf", [], [file], file);

        Assert.Equal("FileDetails", result.Intent);
        Assert.False(result.NeedsContentAnalysis);
        Assert.Equal("repository.get_file", result.ToolName);
    }

    [Fact]
    public void Mcp_folder_documents_generate_typed_references_and_open_links()
    {
        var documentId = Guid.NewGuid();
        var result = new
        {
            roomId = Guid.NewGuid(),
            documents = new[] { new { DocumentId = documentId, Name = "landscap.pdf", Status = "Active" } }
        };

        var references = AssistantEndpoints.ReferencesFromMcp(result);
        var links = AssistantEndpoints.LinksFromMcp(result);

        var reference = Assert.Single(references);
        Assert.Equal("Document", reference.Kind);
        Assert.Equal(documentId, reference.Id);
        Assert.Equal("landscap.pdf", reference.Name);
        var link = Assert.Single(links);
        Assert.Equal("Open landscap.pdf", link.Label);
        Assert.Equal($"/viewer/{documentId}", link.Href);
    }

    private static ApplicationUser UserWithPermissions(params string[] permissions) =>
        new("test-user", "test-tenant", "Test User", "test@example.com", true,
            new HashSet<string>(StringComparer.OrdinalIgnoreCase),
            new HashSet<string>(StringComparer.OrdinalIgnoreCase),
            new HashSet<ExternalIdentity>())
        {
            Permissions = permissions.ToHashSet(StringComparer.OrdinalIgnoreCase)
        };
}
