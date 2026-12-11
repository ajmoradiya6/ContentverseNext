using Contentverse.Api.Infrastructure;
using Contentverse.Modules.Configuration;
using Contentverse.Modules.Forms;
using Contentverse.Modules.Identity;
using Contentverse.Modules.Licensing;
using Contentverse.Modules.Tenancy;
using Contentverse.Modules.Workflows;
using Microsoft.AspNetCore.Mvc;

namespace Contentverse.Api;

internal static class WorkflowEndpoints
{
    public static void MapWorkflowEndpoints(this WebApplication app, IConfiguration configuration)
    {
        var group = app.MapGroup("/admin/workflows").RequireAuthorizationIfKeycloak(configuration);

        group.MapGet("/requirement-types", async (
            [FromServices] ITenantContextAccessor tenant, [FromServices] IIdentityResolver identity, CancellationToken ct) =>
        {
            var admin = await SaasAdministrationEndpoints.ResolveTenantAdminAsync(tenant, identity, ct);
            return admin.User is null ? admin.Error! : Results.Ok(WorkflowRequirementCatalog.All);
        });

        group.MapGet("/blocks", async (
            [FromServices] ITenantContextAccessor tenant, [FromServices] IIdentityResolver identity, CancellationToken ct) =>
        {
            var admin = await SaasAdministrationEndpoints.ResolveTenantAdminAsync(tenant, identity, ct);
            return admin.User is null ? admin.Error! : Results.Ok(CommonWorkflowBlockCatalog.All);
        });

        group.MapGet("/block-templates", async (
            [FromServices] ITenantContextAccessor tenant, [FromServices] IIdentityResolver identity,
            [FromServices] IWorkflowRepository repository, CancellationToken ct) =>
        {
            var admin = await SaasAdministrationEndpoints.ResolveTenantAdminAsync(tenant, identity, ct);
            return admin.User is null
                ? admin.Error!
                : Results.Ok(await repository.ListBlockTemplatesAsync(tenant.Current.TenantId, ct));
        });

        group.MapPost("/block-templates", async (
            [FromBody] SaveWorkflowBlockTemplateRequest request,
            [FromServices] ITenantContextAccessor tenant, [FromServices] IIdentityResolver identity,
            [FromServices] IWorkflowRepository repository, CancellationToken ct) =>
        {
            var admin = await SaasAdministrationEndpoints.ResolveTenantAdminAsync(tenant, identity, ct);
            if (admin.User is null) return admin.Error!;
            var saved = await repository.CreateBlockTemplateAsync(new(
                tenant.Current.TenantId, request.TemplateCode, request.Name, request.Description,
                request.Content, admin.User.UserId), ct);
            return Results.Created($"/admin/workflows/block-templates/{saved.TemplateId}", saved);
        });

        group.MapPost("/guided-preview", async (
            [FromBody] System.Text.Json.JsonElement payload,
            [FromServices] ITenantContextAccessor tenant, [FromServices] IIdentityResolver identity,
            [FromServices] IWorkflowRepository repository, CancellationToken ct) =>
        {
            var admin = await SaasAdministrationEndpoints.ResolveTenantAdminAsync(tenant, identity, ct);
            if (admin.User is null) return admin.Error!;
            var jsonOptions = new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web);
            var request = (payload.TryGetProperty("answers", out _) || payload.TryGetProperty("Answers", out _))
                ? System.Text.Json.JsonSerializer.Deserialize<GuidedWorkflowPreviewRequest>(payload.GetRawText(), jsonOptions)
                : new(System.Text.Json.JsonSerializer.Deserialize<GuidedWorkflowGenerationRequest>(payload.GetRawText(), jsonOptions)
                    ?? throw new ArgumentException("Guided Workflow answers are required."));
            if (request?.Answers is null) throw new ArgumentException("Guided Workflow answers are required.");
            WorkflowBlockTemplate? block = null;
            if (request.Answers.ReusableBlockTemplateId is Guid templateId)
            {
                block = (await repository.ListBlockTemplatesAsync(tenant.Current.TenantId, ct))
                    .FirstOrDefault(value => value.TemplateId == templateId);
                if (block is null) return Results.BadRequest(new
                {
                    error = "WorkflowBlockTemplateUnavailable",
                    message = "Choose a reusable block that belongs to this organization."
                });
            }
            return Results.Ok(request.ExistingGraph is null
                ? GuidedWorkflowCompiler.Generate(request.Answers, block)
                : GuidedWorkflowCompiler.Regenerate(request.Answers, request.ExistingGraph, block));
        }).Accepts<GuidedWorkflowPreviewRequest>("application/json");

        group.MapGet("/participants", async (
            ITenantContextAccessor tenant, IIdentityResolver identity,
            ISaasAdministrationRepository administration, CancellationToken ct) =>
        {
            var admin = await SaasAdministrationEndpoints.ResolveTenantAdminAsync(tenant, identity, ct);
            if (admin.User is null) return admin.Error!;
            var members = await administration.ListMembersWithPermissionAsync(
                tenant.Current.TenantId, WorkflowPermissionCodes.ParticipateInTasks, ct);
            return Results.Ok(members);
        });

        group.MapGet("", async (
            ITenantContextAccessor tenant, IIdentityResolver identity, IWorkflowRepository repository,
            CancellationToken ct) =>
        {
            var admin = await SaasAdministrationEndpoints.ResolveTenantAdminAsync(tenant, identity, ct);
            return admin.User is null ? admin.Error! : Results.Ok(await repository.ListAsync(tenant.Current.TenantId, ct));
        });

        group.MapGet("/{workflowId:guid}", async (
            Guid workflowId, ITenantContextAccessor tenant, IIdentityResolver identity,
            IWorkflowRepository repository, CancellationToken ct) =>
        {
            var admin = await SaasAdministrationEndpoints.ResolveTenantAdminAsync(tenant, identity, ct);
            if (admin.User is null) return admin.Error!;
            var value = await repository.FindAsync(tenant.Current.TenantId, workflowId, ct);
            return value is null ? Results.NotFound() : Results.Ok(value);
        });

        group.MapGet("/{workflowId:guid}/versions", async (
            Guid workflowId, ITenantContextAccessor tenant, IIdentityResolver identity,
            IWorkflowRepository repository, CancellationToken ct) =>
        {
            var admin = await SaasAdministrationEndpoints.ResolveTenantAdminAsync(tenant, identity, ct);
            if (admin.User is null) return admin.Error!;
            return await repository.FindAsync(tenant.Current.TenantId, workflowId, ct) is null
                ? Results.NotFound()
                : Results.Ok(await repository.ListVersionsAsync(tenant.Current.TenantId, workflowId, ct));
        });

        group.MapPost("/validate", async (
            [FromBody] SaveWorkflowRequest request,
            ITenantContextAccessor tenant, IIdentityResolver identity, CancellationToken ct) =>
        {
            var admin = await SaasAdministrationEndpoints.ResolveTenantAdminAsync(tenant, identity, ct);
            if (admin.User is null) return admin.Error!;
            var errors = WorkflowDefinitionValidator.Validate(
                (request with { RowVersion = null }).ToCommand(
                    null, tenant.Current.TenantId, admin.User.UserId))
                .Concat(WorkflowRequirementValidator.ExecutionErrors(request.Graph)).Distinct().ToArray();
            var warnings = WorkflowDefinitionSafetyInspector.Inspect(request.RoomScope, request.Graph);
            return Results.Ok(new { isValid = errors.Length == 0, errors, warnings });
        });

        group.MapPost("/simulate", async (
            [FromBody] WorkflowSimulationRequest request,
            ITenantContextAccessor tenant, IIdentityResolver identity, CancellationToken ct) =>
        {
            var admin = await SaasAdministrationEndpoints.ResolveTenantAdminAsync(tenant, identity, ct);
            if (admin.User is null) return admin.Error!;
            return Results.Ok(WorkflowSimulator.Simulate(request));
        });

        group.MapPost("", async (
            [FromBody] SaveWorkflowRequest request,
            ITenantContextAccessor tenant, IIdentityResolver identity, IWorkflowRepository repository,
            CancellationToken ct) =>
        {
            var admin = await SaasAdministrationEndpoints.ResolveTenantAdminAsync(tenant, identity, ct);
            if (admin.User is null) return admin.Error!;
            var saved = await repository.SaveDraftAsync(
                request.ToCommand(null, tenant.Current.TenantId, admin.User.UserId), ct);
            return Results.Created($"/admin/workflows/{saved.WorkflowId}", saved);
        });

        group.MapPut("/{workflowId:guid}/draft", async (
            Guid workflowId, [FromBody] SaveWorkflowRequest request,
            ITenantContextAccessor tenant, IIdentityResolver identity, IWorkflowRepository repository,
            CancellationToken ct) =>
        {
            var admin = await SaasAdministrationEndpoints.ResolveTenantAdminAsync(tenant, identity, ct);
            if (admin.User is null) return admin.Error!;
            var before = await repository.FindAsync(tenant.Current.TenantId, workflowId, ct);
            if (before is null) return Results.NotFound();
            var saved = await repository.SaveDraftAsync(
                request.ToCommand(workflowId, tenant.Current.TenantId, admin.User.UserId), ct);
            return Results.Ok(saved);
        });

        group.MapPost("/{workflowId:guid}/activate", async (
            Guid workflowId, [FromBody] WorkflowLifecycleRequest request,
            ITenantContextAccessor tenant, IIdentityResolver identity, IWorkflowRepository repository,
            IIntegrationConnectionRepository connections,
            IInsuranceConnectorCertificationRepository insuranceConnectors, IFormRepository forms,
            IInsuranceClaimDecisionRepository insuranceDecisionPolicies,
            CancellationToken ct) =>
        {
            var admin = await SaasAdministrationEndpoints.ResolveTenantAdminAsync(tenant, identity, ct);
            if (admin.User is null) return admin.Error!;
            var before = await repository.FindAsync(tenant.Current.TenantId, workflowId, ct);
            if (before is null) return Results.NotFound();
            if (!request.ConfirmInFlightInstancesRetainVersion)
                return Results.BadRequest(new
                {
                    error = "WorkflowActivationInFlightConfirmationRequired",
                    message = "Confirm that running instances retain their exact activated revision."
                });
            var safetyWarnings = WorkflowDefinitionSafetyInspector.Inspect(before.RoomScope, before.Graph);
            if (safetyWarnings.Count > 0 && !request.ConfirmPermissionsAndDataExposure)
                return Results.BadRequest(new
                {
                    error = "WorkflowActivationSafetyConfirmationRequired",
                    message = "Review and confirm the workflow permissions and data-exposure warnings before activation.",
                    warnings = safetyWarnings
                });
            var preflight = await ValidateActivationDependenciesAsync(
                tenant.Current.TenantId, before, connections, insuranceConnectors, forms,
                insuranceDecisionPolicies, ct);
            if (preflight.Count > 0)
                return Results.BadRequest(new
                {
                    error = "WorkflowActivationConnectionPreflightFailed",
                    errors = preflight
                });
            var saved = await repository.ActivateAsync(
                tenant.Current.TenantId, workflowId, request.RowVersion, admin.User.UserId, ct);
            return Results.Ok(saved);
        });

        group.MapPost("/{workflowId:guid}/archive", async (
            Guid workflowId, [FromBody] WorkflowLifecycleRequest request,
            ITenantContextAccessor tenant, IIdentityResolver identity, IWorkflowRepository repository,
            CancellationToken ct) =>
        {
            var admin = await SaasAdministrationEndpoints.ResolveTenantAdminAsync(tenant, identity, ct);
            if (admin.User is null) return admin.Error!;
            var before = await repository.FindAsync(tenant.Current.TenantId, workflowId, ct);
            if (before is null) return Results.NotFound();
            var saved = await repository.ArchiveAsync(
                tenant.Current.TenantId, workflowId, request.RowVersion, admin.User.UserId, ct);
            return Results.Ok(saved);
        });

        app.MapGet("/admin/document-types/{documentTypeId:guid}/workflow", async (
            Guid documentTypeId, ITenantContextAccessor tenant, IIdentityResolver identity,
            IWorkflowRepository repository, CancellationToken ct) =>
        {
            var admin = await SaasAdministrationEndpoints.ResolveTenantAdminAsync(tenant, identity, ct);
            if (admin.User is null) return admin.Error!;
            var values = await repository.ListDocumentTypeAssignmentsAsync(
                tenant.Current.TenantId, documentTypeId, ct);
            return values.Count == 0 ? Results.NotFound() : Results.Ok(values[0]);
        }).RequireAuthorizationIfKeycloak(configuration);

        app.MapGet("/admin/document-types/{documentTypeId:guid}/workflows", async (
            Guid documentTypeId, ITenantContextAccessor tenant, IIdentityResolver identity,
            IWorkflowRepository repository, CancellationToken ct) =>
        {
            var admin = await SaasAdministrationEndpoints.ResolveTenantAdminAsync(tenant, identity, ct);
            if (admin.User is null) return admin.Error!;
            return Results.Ok(await repository.ListDocumentTypeAssignmentsAsync(
                tenant.Current.TenantId, documentTypeId, ct));
        }).RequireAuthorizationIfKeycloak(configuration);

        app.MapPut("/admin/document-types/{documentTypeId:guid}/workflow", async (
            Guid documentTypeId, [FromBody] AssignWorkflowRequest request,
            ITenantContextAccessor tenant, IIdentityResolver identity, IWorkflowRepository repository,
            CancellationToken ct) =>
        {
            var admin = await SaasAdministrationEndpoints.ResolveTenantAdminAsync(tenant, identity, ct);
            if (admin.User is null) return admin.Error!;
            var saved = await repository.AssignToDocumentTypeAsync(
                tenant.Current.TenantId, documentTypeId, request.WorkflowId,
                request.WorkflowVersionNumber, admin.User.UserId, ct);
            return Results.Ok(saved);
        }).RequireAuthorizationIfKeycloak(configuration);
    }

    private static async ValueTask<IReadOnlyList<WorkflowActivationPreflightError>>
        ValidateActivationDependenciesAsync(
            string tenantId,
            WorkflowDefinition workflow,
            IIntegrationConnectionRepository repository,
            IInsuranceConnectorCertificationRepository insuranceConnectorRepository,
            IFormRepository forms,
            IInsuranceClaimDecisionRepository insuranceDecisionPolicies,
            CancellationToken cancellationToken)
    {
        var nodes = workflow.Graph.Nodes.Where(node => node.NodeType is
            WorkflowNodeType.IntegrationAction or WorkflowNodeType.WebhookApiCall
            or WorkflowNodeType.RequestSignature).ToArray();
        var errors = new List<WorkflowActivationPreflightError>();
        var generationNodes = workflow.Graph.Nodes.Where(node =>
            node.NodeType == WorkflowNodeType.GenerateDocument).ToArray();
        if (generationNodes.Length > 0)
        {
            var templates = (await forms.ListTemplatesAsync(tenantId, cancellationToken))
                .Select(value => value.TemplateId).ToHashSet();
            foreach (var node in generationNodes)
                if (!Guid.TryParse(node.Configuration.GetValueOrDefault("templateId"),
                        out var templateId)
                    || templateId == Guid.Empty || !templates.Contains(templateId))
                    errors.Add(new("WorkflowDocumentTemplateUnavailable", node.NodeId,
                        node.Name,
                        "Choose a governed document template that belongs to this tenant."));
        }
        foreach (var node in workflow.Graph.Nodes.Where(value =>
                     value.NodeType == WorkflowNodeType.InsuranceClaimDecision))
        {
            var policyCode = node.Configuration.GetValueOrDefault("policyCode")?.Trim();
            if (string.IsNullOrWhiteSpace(policyCode)
                || await insuranceDecisionPolicies.FindActivePolicyAsync(
                    tenantId, policyCode, cancellationToken) is null)
                errors.Add(new("WorkflowInsuranceDecisionPolicyUnavailable", node.NodeId,
                    node.Name, "Activate the tenant-governed insurance decision policy before activating this Workflow."));
        }
        if (nodes.Length == 0) return errors;
        var connections = (await repository.ListAsync(tenantId, cancellationToken))
            .ToDictionary(value => value.ConnectionId);
        var insuranceConnectors = (await insuranceConnectorRepository.ListAsync(
            tenantId, cancellationToken)).Where(value =>
                value.Status == InsuranceConnectorCertificationStatus.Active
                && !string.IsNullOrWhiteSpace(value.ConnectorSubject)
                && value.CertificationExpiresAt > DateTimeOffset.UtcNow)
            .ToArray();
        foreach (var node in nodes)
        {
            var key = node.NodeType == WorkflowNodeType.RequestSignature
                ? "providerConnectionId" : "connectionId";
            if (!Guid.TryParse(node.Configuration.GetValueOrDefault(key), out var connectionId)
                || connectionId == Guid.Empty || !connections.TryGetValue(connectionId, out var connection))
            {
                errors.Add(new("WorkflowConnectionUnavailable", node.NodeId, node.Name,
                    "Choose a connection that belongs to this tenant."));
                continue;
            }
            if (connection.Status != IntegrationConnectionStatus.Active)
            {
                errors.Add(new("WorkflowConnectionInactive", node.NodeId, node.Name,
                    "Activate the configured connection before activating this Workflow."));
                continue;
            }
            if (connection.AuthenticationMode != IntegrationAuthenticationMode.None
                && string.IsNullOrWhiteSpace(connection.SecretReference))
            {
                errors.Add(new("WorkflowConnectionCredentialUnavailable", node.NodeId, node.Name,
                    "Configure a centrally managed credential reference for this connection."));
                continue;
            }
            if (node.NodeType == WorkflowNodeType.RequestSignature)
            {
                if (!string.Equals(connection.ProviderCode, "docusign", StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(connection.ProviderCode, "adobe-sign", StringComparison.OrdinalIgnoreCase))
                    errors.Add(new("WorkflowSignatureProviderUnsupported", node.NodeId, node.Name,
                        "Choose an active provider-neutral signature connection supported by the runtime."));
                continue;
            }
            if (string.IsNullOrWhiteSpace(connection.EndpointUri))
            {
                errors.Add(new("WorkflowIntegrationEndpointUnavailable", node.NodeId, node.Name,
                    "Configure the governed HTTPS endpoint for this connection."));
                continue;
            }
            var operationKey = node.Configuration.GetValueOrDefault(
                node.NodeType == WorkflowNodeType.IntegrationAction ? "actionKey" : "operationKey")?.Trim();
            if (string.IsNullOrWhiteSpace(operationKey)) continue;
            var operationErrors = WorkflowIntegrationOperationSettings.Find(
                connection.Settings, operationKey, connection.AuthenticationMode, out _);
            if (operationErrors.Count > 0)
                errors.Add(new("WorkflowIntegrationOperationUnavailable", node.NodeId, node.Name,
                    "The configured operation is not available from this active connection."));
            if (operationKey.StartsWith("insurance.", StringComparison.Ordinal))
            {
                var certified = insuranceConnectors.Any(value =>
                    value.ConnectionId == connectionId
                    && value.ContractVersion == InsuranceConnectorContract.ContractVersion
                    && value.ConformanceSuiteVersion == InsuranceConnectorContract.ConformanceSuiteVersion
                    && value.CertifiedConnectionVersion == connection.Version
                    && value.CertifiedOperations.Contains(operationKey, StringComparer.Ordinal)
                    && value.EvidenceSignature is not null
                    && value.EvidenceSigningKeyId is not null
                    && (!InsuranceConnectorContract.IsFinancial(operationKey)
                        || value.FinancialActionsEnabled
                        && !string.IsNullOrWhiteSpace(value.BusinessApprovalReference)));
                if (!certified)
                    errors.Add(new("WorkflowInsuranceConnectorCertificationUnavailable",
                        node.NodeId, node.Name,
                        InsuranceConnectorContract.IsFinancial(operationKey)
                            ? "Activate a certified insurance adapter with separate financial-action approval."
                            : "Activate an insurance adapter certified for this canonical operation."));
            }
        }
        return errors;
    }

    internal sealed record SaveWorkflowRequest(
        string WorkflowCode,
        string Name,
        string? Description,
        WorkflowRoomScope RoomScope,
        IReadOnlyList<Guid>? RoomIds,
        WorkflowGraphDefinition Graph,
        long? RowVersion)
    {
        public SaveWorkflowCommand ToCommand(Guid? workflowId, string tenantId, string changedBy)
            => new(workflowId, tenantId, WorkflowCode, Name, Description,
                RoomScope, RoomIds ?? [], Graph, RowVersion, changedBy);
    }

    internal sealed record WorkflowLifecycleRequest(
        long RowVersion,
        bool ConfirmInFlightInstancesRetainVersion = false,
        bool ConfirmPermissionsAndDataExposure = false);
    internal sealed record SaveWorkflowBlockTemplateRequest(
        string TemplateCode,
        string Name,
        string? Description,
        WorkflowBlockTemplateContent Content);
    internal sealed record AssignWorkflowRequest(Guid WorkflowId, int WorkflowVersionNumber);
    private sealed record WorkflowActivationPreflightError(
        string Code, Guid NodeId, string NodeName, string Message);
}
