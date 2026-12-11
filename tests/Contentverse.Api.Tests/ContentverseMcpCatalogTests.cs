using Contentverse.Api;
using Contentverse.Modules.Identity;
using Xunit;

namespace Contentverse.Api.Tests;

public sealed class ContentverseMcpCatalogTests
{
    [Fact]
    public void Document_user_receives_permission_aware_repository_and_task_tools()
    {
        var tools = ContentverseMcpCatalog.For(User(IdentityPermissions.DocumentsView));
        Assert.Contains(tools, value => value.Name == "repository.search_entities");
        Assert.Contains(tools, value => value.Name == "repository.get_document_audit");
        Assert.Contains(tools, value => value.Name == "tasks.list_mine");
        Assert.DoesNotContain(tools, value => value.Name == "integrations.list_connections");
    }

    [Fact]
    public void Tenant_administrator_receives_workflow_and_integration_tools()
    {
        var tools = ContentverseMcpCatalog.For(User(IdentityPermissions.TenantAdmin, IdentityPermissions.DocumentsView));
        Assert.Contains(tools, value => value.Name == "workflows.list_definitions");
        Assert.Contains(tools, value => value.Name == "integrations.list_connections");
    }

    [Fact]
    public void Only_preview_tool_is_marked_as_mutating()
    {
        Assert.Single(ContentverseMcpCatalog.All, value => value.MutatesState);
        Assert.Equal("actions.preview", ContentverseMcpCatalog.All.Single(value => value.MutatesState).Name);
    }

    private static ApplicationUser User(params string[] permissions) =>
        new("user", "tenant", "User", "user@example.com", true,
            new HashSet<string>(StringComparer.OrdinalIgnoreCase),
            new HashSet<string>(StringComparer.OrdinalIgnoreCase),
            new HashSet<ExternalIdentity>())
        { Permissions = permissions.ToHashSet(StringComparer.OrdinalIgnoreCase) };
}
