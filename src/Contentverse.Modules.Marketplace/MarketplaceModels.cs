using Contentverse.Modules.DocumentTypes;
using Contentverse.Modules.Workflows;

namespace Contentverse.Modules.Marketplace;

public enum MarketplacePackCategory
{
    GeneralBusiness,
    Insurance,
    Transportation,
    Finance,
    HumanResources,
    Legal,
    Healthcare
}

public enum MarketplaceInstallationStatus
{
    SetupRequired,
    Ready,
    Active,
    UpdateAvailable,
    Archived
}

public sealed record MarketplacePackSummary(
    string PackCode,
    string Version,
    string Name,
    string Description,
    string Publisher,
    MarketplacePackCategory Category,
    string MinimumPlatformVersion,
    string ManifestSha256,
    int WorkflowTemplateCount,
    int DocumentTypeTemplateCount,
    int NotificationTemplateCount,
    int RequiredConnectionCount,
    bool Installed,
    MarketplaceInstallationStatus? InstallationStatus,
    string? InstalledVersion);

public sealed record MarketplaceConnectionSlot(
    string SlotKey,
    string Name,
    string Description,
    bool Required,
    IReadOnlyList<string> RequiredOperations)
{
    public IReadOnlyList<MarketplaceConnectionOutputRequirement> RequiredOutputMappings { get; init; } = [];
}

public sealed record MarketplaceConnectionOutputRequirement(
    string OperationKey,
    string TargetFieldKey,
    string Description)
{
    public MarketplaceOutputBindingRequirement? RequiredBinding { get; init; }
}

public sealed record MarketplaceConnectionCompatibility(
    string SlotKey,
    Guid ConnectionId,
    string DisplayName,
    string ProviderCode,
    bool Compatible,
    IReadOnlyList<string> Issues,
    bool SyntheticDataOnly);

public enum MarketplaceOutputBindingKind
{
    Direct,
    Reduction
}

public sealed record MarketplaceOutputBindingRequirement(
    MarketplaceOutputBindingKind BindingKind,
    string SourcePath,
    string? ValuePath,
    string? ReductionOperator,
    string? EmptyValueJson);

public sealed record MarketplaceRoleSlot(
    string SlotKey,
    string Name,
    string Description,
    bool Required);

public sealed record MarketplaceAssignmentSlot(
    string SlotKey,
    string Name,
    string Description,
    bool Required,
    string RecommendedCompletionRule = "AnyOne");

public enum MarketplaceResourceKind
{
    GenerationTemplate
}

public sealed record MarketplaceResourceSlot(
    string SlotKey,
    string Name,
    string Description,
    bool Required,
    MarketplaceResourceKind ResourceKind);

public sealed record MarketplaceDocumentFieldTemplate(
    string FieldKey,
    string Label,
    DocumentMetadataFieldType FieldType,
    bool IsRequired,
    bool IsSearchable,
    bool IsSensitive,
    IReadOnlyList<string> Options,
    string? HelpText = null);

public sealed record MarketplaceDocumentTypeTemplate(
    string TemplateKey,
    string TypeCode,
    string Name,
    string Description,
    string IconKey,
    bool AllowMultipleFiles,
    IReadOnlyList<MarketplaceDocumentFieldTemplate> Fields);

public sealed record MarketplaceWorkflowTemplate(
    string TemplateKey,
    string Name,
    string Description,
    string SuggestedWorkflowCode,
    string DocumentTypeTemplateKey,
    WorkflowGraphDefinition Graph);

public sealed record MarketplaceNotificationTemplate(
    string TemplateKey,
    string Name,
    string SubjectTemplate,
    string BodyTemplate,
    string BodyFormat);

public sealed record MarketplacePackDefinition(
    string PackCode,
    string Version,
    string Name,
    string Description,
    string Publisher,
    MarketplacePackCategory Category,
    string MinimumPlatformVersion,
    string ManifestSha256,
    IReadOnlyList<MarketplaceDocumentTypeTemplate> DocumentTypes,
    IReadOnlyList<MarketplaceWorkflowTemplate> WorkflowTemplates,
    IReadOnlyList<MarketplaceConnectionSlot> ConnectionSlots,
    IReadOnlyList<MarketplaceRoleSlot> RoleSlots,
    IReadOnlyList<MarketplaceResourceSlot> ResourceSlots)
{
    public IReadOnlyList<MarketplaceNotificationTemplate> NotificationTemplates { get; init; } = [];
    public IReadOnlyList<MarketplaceAssignmentSlot> AssignmentSlots { get; init; } = [];
}

public enum MarketplaceSetupStepKind
{
    Review,
    DocumentTypes,
    FormsAndTemplates,
    PeopleAndGroups,
    ConnectionsAndAdapters,
    NotificationsAndReminders,
    WorkflowVariations,
    WorkflowPreview,
    Finish
}

public enum MarketplaceSetupStepStatus { Complete, Current, Blocked, Ready, Optional }

public sealed record MarketplaceSetupStep(
    string StepKey,
    MarketplaceSetupStepKind Kind,
    int Position,
    string Title,
    string Why,
    string WhatWillHappen,
    bool Required,
    MarketplaceSetupStepStatus Status,
    IReadOnlyList<string> Issues)
{
    public string CustomerAction { get; init; } = string.Empty;
    public bool PerformedAutomatically { get; init; }
    public IReadOnlyList<string> Includes { get; init; } = [];
}

public sealed record MarketplacePackSetupPreview(
    string PackCode,
    string PackVersion,
    string PackName,
    IReadOnlyList<MarketplaceSetupStep> Steps);

public sealed record MarketplaceSetupPlan(
    Guid InstallationId,
    string PackCode,
    string PackVersion,
    int CurrentStep,
    int TotalSteps,
    bool ReadyToFinish,
    IReadOnlyList<MarketplaceSetupStep> Steps);

public sealed record MarketplacePackInstallation(
    Guid InstallationId,
    string TenantId,
    string PackCode,
    string InstalledVersion,
    MarketplaceInstallationStatus Status,
    long RowVersion,
    string InstalledBy,
    DateTimeOffset InstalledAt,
    string UpdatedBy,
    DateTimeOffset UpdatedAt,
    IReadOnlyDictionary<string, Guid> ConnectionBindings,
    IReadOnlyDictionary<string, string> RoleBindings,
    IReadOnlyDictionary<string, Guid> ResourceBindings);

public sealed record InstallMarketplacePackCommand(
    string TenantId,
    string PackCode,
    string Version,
    string ManifestSha256,
    string InstalledBy);

public sealed record ConfigureMarketplacePackCommand(
    string TenantId,
    Guid InstallationId,
    long ExpectedRowVersion,
    IReadOnlyDictionary<string, Guid> ConnectionBindings,
    IReadOnlyDictionary<string, string> RoleBindings,
    IReadOnlyDictionary<string, Guid> ResourceBindings,
    bool IsReady,
    string ChangedBy);

public sealed record UpdateMarketplacePackCommand(
    string TenantId,
    Guid InstallationId,
    long ExpectedRowVersion,
    string TargetVersion,
    string TargetManifestSha256,
    bool IsReady,
    string ChangedBy);

public sealed record MarketplacePackUpdatePreview(
    Guid InstallationId,
    string PackCode,
    string InstalledVersion,
    string TargetVersion,
    string TargetManifestSha256,
    bool UpdateAvailable,
    IReadOnlyList<string> AddedWorkflowTemplates,
    IReadOnlyList<string> ChangedWorkflowTemplates,
    IReadOnlyList<string> RemovedWorkflowTemplates,
    IReadOnlyList<string> AddedDocumentTypeTemplates,
    IReadOnlyList<string> ChangedDocumentTypeTemplates,
    IReadOnlyList<string> RemovedDocumentTypeTemplates,
    IReadOnlyList<string> AddedNotificationTemplates,
    IReadOnlyList<string> ChangedNotificationTemplates,
    IReadOnlyList<string> RemovedNotificationTemplates,
    int PreservedWorkflowCount,
    int PreservedDocumentTypeCount,
    int PreservedNotificationTemplateCount,
    bool RequiresConfiguration);

public sealed record CreateMarketplaceWorkflowCommand(
    string TenantId,
    Guid InstallationId,
    string TemplateKey,
    string WorkflowCode,
    string Name,
    string? Description,
    string ChangedBy);

public sealed record MarketplaceInstalledWorkflow(
    string TenantId,
    Guid WorkflowId,
    Guid InstallationId,
    string PackCode,
    string PackVersion,
    string TemplateKey,
    string SourceSha256,
    bool Customized);

public sealed record MarketplaceInstalledDocumentType(
    string TenantId,
    Guid DocumentTypeId,
    Guid InstallationId,
    string PackCode,
    string PackVersion,
    string TemplateKey,
    string SourceSha256,
    bool Customized);

public sealed record MarketplaceInstalledNotificationTemplate(
    string TenantId,
    Guid NotificationTemplateId,
    Guid InstallationId,
    string PackCode,
    string PackVersion,
    string TemplateKey,
    string SourceSha256,
    bool Customized);

public sealed record ProvisionMarketplaceNotificationTemplatesCommand(
    string TenantId,
    Guid InstallationId,
    string PackCode,
    string PackVersion,
    string SourceSha256,
    IReadOnlyList<MarketplaceNotificationTemplate> Templates,
    string ChangedBy);

public sealed class MarketplaceValidationException(string code, string message)
    : ArgumentException(message)
{
    public string Code { get; } = code;
}

public sealed class MarketplaceConcurrencyException(string message) : InvalidOperationException(message);
