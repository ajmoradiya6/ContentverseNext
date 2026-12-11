using System.Reflection;
using Contentverse.Modules.Identity;
using Contentverse.Modules.Repository;
using Contentverse.Modules.Workflows;
using Xunit;

namespace Contentverse.Api.Tests;

public sealed class DocumentEditAuthorizationServiceTests
{
    private static readonly Guid DocumentId = Guid.Parse("10000000-0000-0000-0000-000000000001");
    private static readonly Guid RoomId = Guid.Parse("20000000-0000-0000-0000-000000000001");

    [Fact]
    public async Task Active_assignee_with_workflow_permission_can_edit_without_repository_modify()
    {
        var task = WorkItem("user-1");
        var service = CreateService(RunningWorkflow(task), task, repositoryModify: false);

        var result = await service.AuthorizeAsync("tenant", DocumentId, User("user-1", participate: true));

        Assert.True(result.Allowed);
        Assert.Equal(DocumentEditAuthorizationMode.WorkflowTask, result.Mode);
        Assert.Equal(task.WorkItemId, result.WorkflowWorkItemId);
    }

    [Fact]
    public async Task Repository_editor_cannot_edit_while_workflow_is_assigned_to_someone_else()
    {
        var task = WorkItem("user-1");
        var service = CreateService(RunningWorkflow(task), assignedTask: null, repositoryModify: true);

        var result = await service.AuthorizeAsync("tenant", DocumentId, User("user-2", participate: true));

        Assert.False(result.Allowed);
        Assert.Equal("WorkflowAssignedToAnotherUser", result.ReasonCode);
    }

    [Fact]
    public async Task Outside_workflow_repository_modify_controls_editing()
    {
        var service = CreateService(workflow: null, assignedTask: null, repositoryModify: true);

        var result = await service.AuthorizeAsync("tenant", DocumentId, User("user-1", participate: false));

        Assert.True(result.Allowed);
        Assert.Equal(DocumentEditAuthorizationMode.RepositoryPermission, result.Mode);
    }

    private static DocumentEditAuthorizationService CreateService(
        WorkflowInstanceDetails? workflow, WorkflowWorkItem? assignedTask, bool repositoryModify)
    {
        var documents = Proxy<IDocumentRepository>((method, _) => method.Name switch
        {
            nameof(IDocumentRepository.FindByIdAsync) => ValueTask.FromResult<DocumentRecord?>(Document()),
            _ => throw new NotSupportedException(method.Name)
        });
        var permissions = Proxy<IRepositoryPermissionRepository>((method, _) => method.Name switch
        {
            nameof(IRepositoryPermissionRepository.HasPermissionAsync) => ValueTask.FromResult(repositoryModify),
            _ => throw new NotSupportedException(method.Name)
        });
        var workflows = Proxy<IWorkflowRuntimeRepository>((method, _) => method.Name switch
        {
            nameof(IWorkflowRuntimeRepository.FindForDocumentAsync) =>
                ValueTask.FromResult<WorkflowInstanceDetails?>(workflow),
            nameof(IWorkflowRuntimeRepository.FindMyOpenTaskAsync) =>
                ValueTask.FromResult<WorkflowWorkItem?>(assignedTask),
            _ => throw new NotSupportedException(method.Name)
        });
        return new(documents, permissions, workflows);
    }

    private static T Proxy<T>(Func<MethodInfo, object?[]?, object?> handler) where T : class
    {
        var value = DispatchProxy.Create<T, TestDispatchProxy>();
        ((TestDispatchProxy)(object)value).Handler = handler;
        return value;
    }

    private static ApplicationUser User(string userId, bool participate) => new(
        userId, "tenant", userId, $"{userId}@example.test", true,
        new HashSet<string>(), new HashSet<string>(), new HashSet<ExternalIdentity>())
    {
        Permissions = participate
            ? new HashSet<string>(StringComparer.OrdinalIgnoreCase) { WorkflowPermissionCodes.ParticipateInTasks }
            : new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    };

    private static DocumentRecord Document() => new(
        DocumentId, "tenant", RoomId, "Document", Guid.NewGuid(), "application/pdf", 100,
        "Active", 1, DateTimeOffset.UtcNow);

    private static WorkflowInstanceDetails RunningWorkflow(WorkflowWorkItem task)
    {
        var instance = new WorkflowInstance(
            task.WorkflowInstanceId, "tenant", RoomId, DocumentId, "Document", Guid.NewGuid(),
            task.WorkflowId, 1, "Review", WorkflowInstanceStatus.Running, task.NodeId, task.NodeName,
            1, "starter", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, null);
        return new(instance, [task], []);
    }

    private static WorkflowWorkItem WorkItem(string assignedUserId) => new(
        Guid.NewGuid(), Guid.NewGuid(), DocumentId, "Document", RoomId, "Review", Guid.NewGuid(),
        "Review step", WorkflowNodeType.HumanTask, assignedUserId, null, WorkflowWorkItemStatus.Open,
        DateTimeOffset.UtcNow, null, null, null, null, 1, Guid.NewGuid(), 1,
        WorkflowTaskQueueState.New, null, null, false, [], false, null);

    public class TestDispatchProxy : DispatchProxy
    {
        public Func<MethodInfo, object?[]?, object?> Handler { get; set; } = null!;
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) =>
            Handler(targetMethod!, args);
    }
}
