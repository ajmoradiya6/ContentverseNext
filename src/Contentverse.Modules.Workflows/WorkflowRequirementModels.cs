using System.Text.Json.Serialization;

namespace Contentverse.Modules.Workflows;

public enum WorkflowRequirementKind
{
    InformationUpdate, Document, Answer, Confirmation, InternalTask, Approval, Signature, IntegrationResult
}

public enum WorkflowRequirementCompletion
{
    Submitted, Accepted, Completed, Approved, Signed, Succeeded
}

public enum WorkflowRequirementBindingPurpose { Fulfil, Review, Check }

public sealed record WorkflowRequirementField([property: JsonRequired] Guid DocumentTypeId, [property: JsonRequired] Guid FieldId);

public sealed record WorkflowRequirementDefinition(
    [property: JsonRequired] Guid RequirementId,
    [property: JsonRequired] string Name,
    [property: JsonRequired] WorkflowRequirementKind Kind,
    [property: JsonRequired] bool Required,
    [property: JsonRequired] WorkflowRequirementCompletion Completion,
    string? Instructions = null,
    WorkflowRequirementField? Field = null,
    Guid? SourceNodeId = null)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool UsePrimaryFile { get; init; }
}

public enum WorkflowRequirementStatus { Missing, AwaitingReview, Accepted, Completed, ChangesRequested }
public enum WorkflowRequirementAction { Submit, Accept, RequestChanges }

public sealed record WorkflowRequirementProgress(
    Guid RequirementId, Guid ListId, string ListName, string Name,
    WorkflowRequirementKind Kind, WorkflowRequirementCompletion Completion,
    bool Required, WorkflowRequirementStatus Status, long RowVersion,
    string? Instructions, string? Reason, string? ResponseText,
    bool CanSubmit, bool CanReview, long DocumentRowVersion, Guid? ContentItemId);

public sealed record UpdateWorkflowRequirementCommand(
    string TenantId, Guid WorkItemId, Guid RequirementId,
    string ActorUserId, Guid? ActorCanonicalUserId, IReadOnlySet<string> ActorRoles,
    WorkflowRequirementAction Action, string? ResponseText, Guid? ContentItemId,
    string? Reason, long ExpectedRowVersion, long ExpectedTaskRowVersion, long ExpectedDocumentRowVersion);

public sealed record WorkflowRequirementList(
    [property: JsonRequired] Guid ListId,
    [property: JsonRequired] string Name,
    [property: JsonRequired] IReadOnlyList<WorkflowRequirementDefinition> Items,
    Guid? BeforeNodeId = null);

public sealed record WorkflowRequirementBinding(
    [property: JsonRequired] Guid NodeId,
    [property: JsonRequired] Guid ListId,
    [property: JsonRequired] IReadOnlyList<Guid> RequirementIds,
    [property: JsonRequired] WorkflowRequirementBindingPurpose Purpose);

public sealed record WorkflowRequirementsDefinition(
    [property: JsonRequired] int Version,
    [property: JsonRequired] IReadOnlyList<WorkflowRequirementList> Lists,
    [property: JsonRequired] IReadOnlyList<WorkflowRequirementBinding> Bindings);

public sealed record WorkflowRequirementTypeOption(
    WorkflowRequirementKind Kind,
    string Label,
    string Description,
    IReadOnlyList<WorkflowRequirementCompletion> CompletionRules);

public static class WorkflowRequirementCatalog
{
    public const int CurrentVersion = 1;
    public const int MaximumLists = 20;
    public const int MaximumItemsPerList = 50;
    public const int MaximumItems = 200;
    public const int MaximumBindings = 100;

    public static IReadOnlyList<WorkflowRequirementTypeOption> All { get; } =
    [
        new(WorkflowRequirementKind.InformationUpdate, "Update document information",
            "Choose a Document Type field that must be supplied or corrected.",
            [WorkflowRequirementCompletion.Accepted, WorkflowRequirementCompletion.Submitted]),
        new(WorkflowRequirementKind.Document, "Provide a document",
            "Name a document that someone must provide.",
            [WorkflowRequirementCompletion.Accepted, WorkflowRequirementCompletion.Submitted]),
        new(WorkflowRequirementKind.Answer, "Answer a question",
            "Write the question that someone must answer.",
            [WorkflowRequirementCompletion.Accepted, WorkflowRequirementCompletion.Submitted]),
        new(WorkflowRequirementKind.Confirmation, "Confirm information",
            "Describe the information that someone must confirm.",
            [WorkflowRequirementCompletion.Accepted, WorkflowRequirementCompletion.Submitted]),
        new(WorkflowRequirementKind.InternalTask, "Complete an internal task",
            "Describe work that an authorized internal person must complete.",
            [WorkflowRequirementCompletion.Completed]),
        new(WorkflowRequirementKind.Approval, "Obtain approval",
            "Require a decision from an authorized approver or approval group.",
            [WorkflowRequirementCompletion.Approved]),
        new(WorkflowRequirementKind.Signature, "Sign a document",
            "Use confirmation from a configured signature step.",
            [WorkflowRequirementCompletion.Signed]),
        new(WorkflowRequirementKind.IntegrationResult, "Confirm a system result",
            "Use a confirmed successful result from a configured integration step.",
            [WorkflowRequirementCompletion.Succeeded])
    ];
}
