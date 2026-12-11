using System.Text.Json;
using Contentverse.Modules.Identity;

namespace Contentverse.Api;

internal sealed record AssistantToolDescriptor(
    string Name,
    string Description,
    bool MutatesState = false,
    JsonElement? InputSchema = null);

internal interface IAssistantToolRegistry
{
    IReadOnlyList<AssistantToolDescriptor> AvailableFor(ApplicationUser user);
    bool IsAllowed(string toolName, ApplicationUser user);
}

internal sealed class AssistantToolRegistry : IAssistantToolRegistry
{
    public IReadOnlyList<AssistantToolDescriptor> AvailableFor(ApplicationUser user)
    {
        var tools = ContentverseMcpCatalog.For(user)
            .Where(value => !value.Name.Equals("actions.preview", StringComparison.OrdinalIgnoreCase))
            .Select(value => new AssistantToolDescriptor(value.Name, value.Description, value.MutatesState,
                value.InputSchema))
            .ToList();
        if (user.CanViewDocuments())
        {
            tools.Add(new("repository.list_contents", "Resolve and list accessible repository contents."));
            tools.Add(new("repository.get_file", "Read an authorized file and its parent document metadata."));
            tools.Add(new("repository.analyze_file", "Analyze authorized file bytes with the private AI model."));
        }
        if (user.CanAdministerTenant())
        {
            tools.Add(new("workflows.read", "Read workflow definitions and document workflow history."));
            tools.Add(new("actions.create_workflow_draft",
                "Prepare a governed workflow draft for explicit confirmation. Use for requests to create, build, make, or design a new workflow.",
                true, JsonSerializer.SerializeToElement(new
                {
                    type = "object",
                    properties = new
                    {
                        name = new { type = "string", minLength = 1, maxLength = 160 },
                        description = new { type = new[] { "string", "null" }, maxLength = 500 },
                        template = new { type = "string", @enum = new[] { "StartEnd" } }
                    },
                    required = new[] { "name", "template" }
                })));
        }
        tools.Add(new("actions.advance_task",
            "Prepare a governed action to complete, approve, reject, request changes, resubmit, or send one of the user's open tasks forward. Requires explicit confirmation.",
            true, JsonSerializer.SerializeToElement(new
            {
                type = "object",
                properties = new
                {
                    documentName = new { type = new[] { "string", "null" }, maxLength = 500 },
                    outcome = new { type = new[] { "string", "null" }, @enum = new[] { "Completed", "Approved", "Rejected", "ChangesRequested", "Resubmitted", null } },
                    comment = new { type = new[] { "string", "null" }, maxLength = 1000 }
                }
            })));
        return tools;
    }

    public bool IsAllowed(string toolName, ApplicationUser user) =>
        AvailableFor(user).Any(value => value.Name.Equals(toolName, StringComparison.OrdinalIgnoreCase));
}
