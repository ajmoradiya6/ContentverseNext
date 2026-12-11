using Contentverse.Modules.Configuration;
using Contentverse.Modules.Identity;
using Contentverse.Modules.Tenancy;
using Contentverse.Modules.Workflows;
using System.Security.Cryptography;
using System.Text;

namespace Contentverse.Api;

internal static class InsuranceConnectorEndpoints
{
    public static void MapInsuranceConnectorEndpoints(
        this WebApplication app, IConfiguration configuration)
    {
        var group = app.MapGroup("/admin/integrations/insurance-connectors")
            .RequireAuthorizationIfKeycloak(configuration);

        group.MapGet("/contract", async (ITenantContextAccessor tenant,
            IIdentityResolver identity, CancellationToken cancellationToken) =>
        {
            var admin = await SaasAdministrationEndpoints.ResolveTenantAdminAsync(
                tenant, identity, cancellationToken);
            if (admin.User is null) return admin.Error!;
            return Results.Ok(new
            {
                contractVersion = InsuranceConnectorContract.ContractVersion,
                conformanceSuiteVersion = InsuranceConnectorContract.ConformanceSuiteVersion,
                schemaCatalog = InsuranceConnectorContract.SchemaCatalogPath,
                operations = InsuranceConnectorContract.Operations,
                requiredCoreOperations = InsuranceConnectorContract.CoreOperationCodes
                    .OrderBy(value => value, StringComparer.Ordinal)
            });
        });

        group.MapGet("/contract/schema", async (ITenantContextAccessor tenant,
            IIdentityResolver identity, CancellationToken cancellationToken) =>
        {
            var admin = await SaasAdministrationEndpoints.ResolveTenantAdminAsync(
                tenant, identity, cancellationToken);
            if (admin.User is null) return admin.Error!;
            return Results.Text(InsuranceConnectorJsonSchemaCatalog.Json,
                "application/schema+json", Encoding.UTF8);
        });

        group.MapGet("/adapters", async (ITenantContextAccessor tenant,
            IIdentityResolver identity, IInsuranceConnectorCertificationRepository repository,
            CancellationToken cancellationToken) =>
        {
            var admin = await SaasAdministrationEndpoints.ResolveTenantAdminAsync(
                tenant, identity, cancellationToken);
            if (admin.User is null) return admin.Error!;
            var adapters = await repository.ListAsync(
                tenant.Current.TenantId, cancellationToken);
            return Results.Ok(adapters.Select(ToAdapterAdministrationResponse));
        });

        group.MapGet("/adapters/compliance-assessments", async (
            ITenantContextAccessor tenant, IIdentityResolver identity,
            IInsuranceConnectorCertificationRepository repository,
            CancellationToken cancellationToken) =>
        {
            var admin = await SaasAdministrationEndpoints.ResolveTenantAdminAsync(
                tenant, identity, cancellationToken);
            if (admin.User is null) return admin.Error!;
            return Results.Ok(await repository.AssessComplianceAsync(
                tenant.Current.TenantId, cancellationToken));
        });

        group.MapGet("/adapters/{adapterId:guid}/events", async (Guid adapterId,
            ITenantContextAccessor tenant, IIdentityResolver identity,
            IInsuranceConnectorCertificationRepository repository,
            CancellationToken cancellationToken) =>
        {
            var admin = await SaasAdministrationEndpoints.ResolveTenantAdminAsync(
                tenant, identity, cancellationToken);
            if (admin.User is null) return admin.Error!;
            if (await repository.FindAsync(tenant.Current.TenantId, adapterId,
                    cancellationToken) is null) return Results.NotFound();
            return Results.Ok(await repository.ListEventsAsync(
                tenant.Current.TenantId, adapterId, cancellationToken));
        });

        group.MapGet("/conformance-sessions", async (int? limit,
            ITenantContextAccessor tenant, IIdentityResolver identity,
            IInsuranceConnectorConformanceSessionRepository repository,
            CancellationToken cancellationToken) =>
        {
            var admin = await SaasAdministrationEndpoints.ResolveTenantAdminAsync(
                tenant, identity, cancellationToken);
            if (admin.User is null) return admin.Error!;
            var sessions = await repository.ListAsync(tenant.Current.TenantId,
                Math.Clamp(limit ?? 50, 1, 200), cancellationToken);
            return Results.Ok(sessions.Select(ToAdministrationResponse));
        });

        group.MapGet("/conformance-sessions/{sessionId:guid}", async (Guid sessionId,
            ITenantContextAccessor tenant, IIdentityResolver identity,
            IInsuranceConnectorConformanceSessionRepository repository,
            CancellationToken cancellationToken) =>
        {
            var admin = await SaasAdministrationEndpoints.ResolveTenantAdminAsync(
                tenant, identity, cancellationToken);
            if (admin.User is null) return admin.Error!;
            var session = await repository.FindAsync(
                tenant.Current.TenantId, sessionId, cancellationToken);
            return session is null ? Results.NotFound()
                : Results.Ok(ToAdministrationResponse(session));
        });

        group.MapGet("/conformance-sessions/{sessionId:guid}/events", async (Guid sessionId,
            ITenantContextAccessor tenant, IIdentityResolver identity,
            IInsuranceConnectorConformanceSessionRepository repository,
            CancellationToken cancellationToken) =>
        {
            var admin = await SaasAdministrationEndpoints.ResolveTenantAdminAsync(
                tenant, identity, cancellationToken);
            if (admin.User is null) return admin.Error!;
            if (await repository.FindAsync(tenant.Current.TenantId, sessionId,
                    cancellationToken) is null) return Results.NotFound();
            return Results.Ok(await repository.ListEventsAsync(
                tenant.Current.TenantId, sessionId, cancellationToken));
        });

        group.MapPost("/adapters/{adapterId:guid}/conformance-sessions", async (Guid adapterId,
            StartConformanceSessionRequest request, ITenantContextAccessor tenant,
            IIdentityResolver identity, IInsuranceConnectorConformanceSessionRepository repository,
            IInsuranceConnectorEvidenceSigner signer, CancellationToken cancellationToken) =>
        {
            var admin = await SaasAdministrationEndpoints.ResolveTenantAdminAsync(
                tenant, identity, cancellationToken);
            if (admin.User is null) return admin.Error!;
            if (!signer.IsConfigured)
                return Results.Json(new { error = "InsuranceConformanceSigningUnavailable" },
                    statusCode: StatusCodes.Status503ServiceUnavailable);
            var maximumAttempts = request.MaximumAttempts ?? 3;
            if (maximumAttempts is < 1 or > 10)
                return Invalid(["Maximum attempts must be between 1 and 10."]);
            try
            {
                var session = await repository.CreateAsync(
                    new(Guid.NewGuid(), tenant.Current.TenantId, adapterId,
                        request.ExpectedAdapterVersion, maximumAttempts, admin.User.UserId),
                    cancellationToken);
                return Results.Created(
                    $"/admin/integrations/insurance-connectors/conformance-sessions/{session.SessionId:D}",
                    ToAdministrationResponse(session));
            }
            catch (IntegrationConnectionConcurrencyException exception)
            {
                return Results.Conflict(new
                    { error = "InsuranceConformanceSessionConflict", message = exception.Message });
            }
        });

        group.MapPost("/conformance-sessions/{sessionId:guid}/cancel", async (Guid sessionId,
            CancelConformanceSessionRequest request, ITenantContextAccessor tenant,
            IIdentityResolver identity, IInsuranceConnectorConformanceSessionRepository repository,
            CancellationToken cancellationToken) =>
        {
            var admin = await SaasAdministrationEndpoints.ResolveTenantAdminAsync(
                tenant, identity, cancellationToken);
            if (admin.User is null) return admin.Error!;
            try
            {
                var session = await repository.CancelAsync(tenant.Current.TenantId,
                    sessionId, request.ExpectedVersion, admin.User.UserId, cancellationToken);
                return Results.Ok(ToAdministrationResponse(session));
            }
            catch (IntegrationConnectionConcurrencyException exception)
            {
                return Results.Conflict(new
                    { error = "InsuranceConformanceSessionConflict", message = exception.Message });
            }
        });

        group.MapPost("/conformance-jobs/claim", async (ConformanceJobClaimRequest request,
            ITenantContextAccessor tenant, IIdentityResolver identity,
            IInsuranceConnectorConformanceSessionRepository repository,
            CancellationToken cancellationToken) =>
        {
            var connector = await ResolveActiveConnectorAsync(tenant, identity, cancellationToken);
            if (connector.User is null) return connector.Error!;
            if (!ValidWorkerInstance(request.WorkerInstance))
                return Invalid(["Connector worker instance is invalid."]);
            var take = request.Take ?? 8;
            var leaseSeconds = request.LeaseSeconds ?? 300;
            if (take is < 1 or > 25 || leaseSeconds is < 30 or > 1800)
                return Invalid(["Conformance claim bounds are invalid."]);
            var workerId = ConformanceWorkerId(tenant.Current.TenantId,
                connector.User.UserId, request.WorkerInstance);
            return Results.Ok(await repository.ClaimAsync(tenant.Current.TenantId,
                workerId, connector.User.UserId, take, TimeSpan.FromSeconds(leaseSeconds),
                cancellationToken));
        });

        group.MapPost("/conformance-jobs/{jobId:guid}/complete", async (Guid jobId,
            ConformanceJobCompletionRequest request, ITenantContextAccessor tenant,
            IIdentityResolver identity, IInsuranceConnectorConformanceSessionRepository repository,
            IInsuranceConnectorEvidenceSigner signer, CancellationToken cancellationToken) =>
        {
            var connector = await ResolveActiveConnectorAsync(tenant, identity, cancellationToken);
            if (connector.User is null) return connector.Error!;
            if (!ValidWorkerInstance(request.WorkerInstance) || request.LeaseId == Guid.Empty
                || request.Attempt < 1 || request.Response?.GetRawText().Length > 65_536
                || request.Succeeded && request.Response?.ValueKind != System.Text.Json.JsonValueKind.Object
                || !request.Succeeded && !ValidErrorCode(request.ErrorCode))
                return Invalid(["Conformance completion is invalid."]);
            var workerId = ConformanceWorkerId(tenant.Current.TenantId,
                connector.User.UserId, request.WorkerInstance);
            Guid? readySessionId;
            try
            {
                readySessionId = await repository.CompleteJobAsync(new(
                    tenant.Current.TenantId, jobId, workerId, request.LeaseId, request.Attempt,
                    request.Succeeded, request.Response, request.ErrorCode, connector.User.UserId),
                    cancellationToken);
            }
            catch (InvalidOperationException)
            {
                return Results.Conflict(new { error = "InsuranceConformanceLeaseLost" });
            }
            if (readySessionId is null)
                return Results.Ok(new { status = "Accepted" });
            var finalized = await FinalizeConformanceSessionAsync(tenant.Current.TenantId,
                readySessionId.Value, connector.User.UserId, repository, signer, cancellationToken);
            return Results.Ok(ToAdministrationResponse(finalized));
        });

        group.MapPost("/conformance/reference/run", async (ReferenceConformanceRequest request,
            ITenantContextAccessor tenant, IIdentityResolver identity,
            IInsuranceConnectorEvidenceSigner signer, CancellationToken cancellationToken) =>
        {
            var admin = await SaasAdministrationEndpoints.ResolveTenantAdminAsync(
                tenant, identity, cancellationToken);
            if (admin.User is null) return admin.Error!;
            if (request.AdapterId == Guid.Empty)
                return Invalid(["A reference adapter identifier is required."]);
            if (!signer.IsConfigured)
                return Results.Json(new { error = "InsuranceConformanceSigningUnavailable" },
                    statusCode: StatusCodes.Status503ServiceUnavailable);
            var adapter = new ReferenceInsuranceSandboxAdapter(request.AdapterId);
            var evidence = await new InsuranceConnectorConformanceRunner().RunAsync(
                adapter, DateTimeOffset.UtcNow, cancellationToken);
            return Results.Ok(signer.Sign(evidence));
        });

        group.MapPost("/reference-sandbox/provision", async (
            ReferenceSandboxProvisionRequest request,
            ITenantContextAccessor tenant, IIdentityResolver identity,
            IIntegrationConnectionRepository connections,
            IInsuranceConnectorCertificationRepository adapters,
            IInsuranceConnectorEvidenceSigner signer,
            CancellationToken cancellationToken) =>
        {
            var admin = await SaasAdministrationEndpoints.ResolveTenantAdminAsync(
                tenant, identity, cancellationToken);
            if (admin.User is null) return admin.Error!;
            if (!configuration.GetValue("ReferenceInsuranceSandbox:ProvisioningEnabled", false))
                return Results.NotFound();
            if (!signer.IsConfigured)
                return Results.Json(new { error = "InsuranceConformanceSigningUnavailable" },
                    statusCode: StatusCodes.Status503ServiceUnavailable);
            var connectorSubject = request.ConnectorSubject?.Trim();
            if (string.IsNullOrWhiteSpace(connectorSubject) || connectorSubject.Length > 200
                || string.Equals(connectorSubject, admin.User.UserId, StringComparison.Ordinal))
                return Invalid(["A dedicated connector OAuth subject, separate from the administrator, is required."]);

            var tenantId = tenant.Current.TenantId;
            var existingConnection = (await connections.ListAsync(tenantId, cancellationToken))
                .FirstOrDefault(value => value.ProviderCode.Equals(
                    ReferenceInsuranceSandboxSettings.ProviderCode,
                    StringComparison.OrdinalIgnoreCase));
            var connectionId = existingConnection?.ConnectionId ?? Guid.NewGuid();
            var connectionCommand = new SaveIntegrationConnectionCommand(
                connectionId, tenantId, ReferenceInsuranceSandboxSettings.ProviderCode,
                "Reference insurance sandbox", IntegrationConnectionStatus.Active,
                IntegrationAuthenticationMode.None,
                ReferenceInsuranceSandboxSettings.EndpointUri, null,
                ReferenceInsuranceSandboxSettings.CreateWorkflowSettings(),
                existingConnection?.Version, admin.User.UserId);
            var connectionErrors = IntegrationConnectionValidator.Validate(connectionCommand);
            if (connectionErrors.Count > 0) return Invalid(connectionErrors);

            IntegrationConnection connection;
            try
            {
                connection = await connections.SaveAsync(connectionCommand, cancellationToken);
            }
            catch (IntegrationConnectionConcurrencyException exception)
            {
                return Results.Conflict(new
                    { error = "ReferenceInsuranceSandboxConflict", message = exception.Message });
            }

            var existingAdapter = (await adapters.ListAsync(tenantId, cancellationToken))
                .FirstOrDefault(value => value.ConnectionId == connection.ConnectionId
                    && value.AdapterCode == ReferenceInsuranceSandboxSettings.AdapterCode);
            var adapterId = existingAdapter?.AdapterId ?? Guid.NewGuid();
            var draftCommand = new SaveInsuranceConnectorAdapterCommand(
                adapterId, tenantId, connection.ConnectionId,
                ReferenceInsuranceSandboxSettings.AdapterCode,
                ReferenceInsuranceSandboxSettings.AdapterVersion,
                "Contentverse deterministic sandbox",
                connectorSubject,
                InsuranceConnectorContract.Operations.Select(value => value.OperationCode).ToArray(),
                existingAdapter?.Version, admin.User.UserId);
            var draftErrors = InsuranceConnectorCertificationValidator.Validate(draftCommand);
            if (draftErrors.Count > 0) return Invalid(draftErrors);

            try
            {
                var draft = await adapters.SaveDraftAsync(draftCommand, cancellationToken);
                var sandbox = new ReferenceInsuranceSandboxAdapter(adapterId,
                    connectorSubject, connection.Version);
                var evidence = await new InsuranceConnectorConformanceRunner().RunAsync(
                    sandbox, DateTimeOffset.UtcNow, cancellationToken);
                var attestation = signer.Sign(evidence);
                var certifyCommand = new CertifyInsuranceConnectorAdapterCommand(
                    adapterId, tenantId, evidence.PassedOperations,
                    evidence.ConformanceSuiteVersion, attestation.EvidenceSha256,
                    attestation.Signature, attestation.SigningKeyId, connection.Version,
                    evidence.ExpiresAt, draft.Version, admin.User.UserId);
                var certificationErrors = InsuranceConnectorCertificationValidator.Validate(
                    certifyCommand, draft, DateTimeOffset.UtcNow);
                if (certificationErrors.Count > 0) return Invalid(certificationErrors);
                var certified = await adapters.CertifyAsync(certifyCommand, cancellationToken);
                var activateCommand = new ActivateInsuranceConnectorAdapterCommand(
                    adapterId, tenantId, true,
                    ReferenceInsuranceSandboxSettings.SyntheticApprovalReference,
                    certified.Version, admin.User.UserId);
                var activationErrors = InsuranceConnectorCertificationValidator.Validate(
                    activateCommand, certified, DateTimeOffset.UtcNow);
                if (activationErrors.Count > 0) return Invalid(activationErrors);
                var active = await adapters.ActivateAsync(activateCommand, cancellationToken);
                return Results.Ok(new
                {
                    connection = new
                    {
                        connection.ConnectionId,
                        connection.ProviderCode,
                        connection.DisplayName,
                        connection.Status,
                        connection.Version
                    },
                    adapter = ToAdapterAdministrationResponse(active),
                    syntheticDataOnly = true,
                    connectorSubject,
                    agentProtocol = "/admin/integrations/insurance-connectors/reference-sandbox/workflow-jobs"
                });
            }
            catch (IntegrationConnectionConcurrencyException exception)
            {
                return Results.Conflict(new
                    { error = "ReferenceInsuranceSandboxConflict", message = exception.Message });
            }
        });

        group.MapPost("/reference-sandbox/workflow-jobs/claim", async (
            ReferenceSandboxJobClaimRequest request,
            ITenantContextAccessor tenant, IIdentityResolver identity,
            IInsuranceConnectorCertificationRepository adapters,
            IWorkflowIntegrationJobQueue queue, CancellationToken cancellationToken) =>
        {
            var connector = await ResolveReferenceSandboxConnectorAsync(
                tenant, identity, adapters, cancellationToken);
            if (connector.User is null) return connector.Error!;
            if (!ValidWorkerInstance(request.WorkerInstance))
                return Invalid(["Connector worker instance is invalid."]);
            var take = request.Take ?? 10;
            var leaseSeconds = request.LeaseSeconds ?? 300;
            if (take is < 1 or > 25 || leaseSeconds is < 30 or > 1_800)
                return Invalid(["Connector claim bounds are invalid."]);
            var workerId = ReferenceSandboxWorkerId(tenant.Current.TenantId,
                connector.User.UserId, request.WorkerInstance);
            var leases = await queue.ClaimForTenantProviderAsync(tenant.Current.TenantId,
                ReferenceInsuranceSandboxSettings.ProviderCode, workerId,
                connector.User.UserId, take, TimeSpan.FromSeconds(leaseSeconds),
                cancellationToken);
            return Results.Ok(leases.Select(value => new ReferenceSandboxJobResponse(
                value.WorkflowIntegrationJobId, value.DocumentId, value.WorkflowInstanceId,
                value.NodeId, value.ConnectionId, value.ConnectionVersion, value.JobKind,
                value.OperationKey,
                System.Text.Json.JsonSerializer.Deserialize<System.Text.Json.JsonElement>(
                    value.RequestJson), value.Attempt, value.MaximumAttempts,
                value.LeaseExpiresAt)));
        });

        group.MapPost("/reference-sandbox/workflow-jobs/{jobId:guid}/complete", async (
            Guid jobId, ReferenceSandboxJobCompletionRequest request,
            ITenantContextAccessor tenant, IIdentityResolver identity,
            IInsuranceConnectorCertificationRepository adapters,
            IWorkflowIntegrationJobQueue queue, CancellationToken cancellationToken) =>
        {
            var connector = await ResolveReferenceSandboxConnectorAsync(
                tenant, identity, adapters, cancellationToken);
            if (connector.User is null) return connector.Error!;
            if (!ValidWorkerInstance(request.WorkerInstance) || request.Attempt < 1
                || request.Response.HasValue
                    && request.Response.Value.ValueKind != System.Text.Json.JsonValueKind.Object
                || request.ErrorCode?.Length > 120 || request.ErrorMessage?.Length > 2_000
                || request.ErrorCode is not null && !ValidErrorCode(request.ErrorCode)
                || !request.Succeeded && string.IsNullOrWhiteSpace(request.ErrorCode))
                return Invalid(["Connector completion is invalid."]);
            var workerId = ReferenceSandboxWorkerId(tenant.Current.TenantId,
                connector.User.UserId, request.WorkerInstance);
            try
            {
                await queue.CompleteForTenantAsync(tenant.Current.TenantId, jobId, workerId,
                    connector.User.UserId, request.Attempt, request.Succeeded,
                    request.Response?.GetRawText(), request.ErrorCode, request.ErrorMessage,
                    cancellationToken);
                return Results.Ok(new { status = "Accepted" });
            }
            catch (InvalidOperationException)
            {
                return Results.Conflict(new { error = "ConnectorLeaseLost" });
            }
            catch (ArgumentException)
            {
                return Invalid(["Connector completion is invalid."]);
            }
        });

        group.MapPut("/adapters/{adapterId:guid}", async (Guid adapterId,
            SaveAdapterRequest request, ITenantContextAccessor tenant, IIdentityResolver identity,
            IInsuranceConnectorCertificationRepository repository,
            CancellationToken cancellationToken) =>
        {
            var admin = await SaasAdministrationEndpoints.ResolveTenantAdminAsync(
                tenant, identity, cancellationToken);
            if (admin.User is null) return admin.Error!;
            var command = new SaveInsuranceConnectorAdapterCommand(
                adapterId, tenant.Current.TenantId, request.ConnectionId, request.AdapterCode,
                request.AdapterVersion, request.CustomerSystemProfile, request.ConnectorSubject,
                request.SupportedOperations ?? [], request.ExpectedVersion, admin.User.UserId);
            var errors = InsuranceConnectorCertificationValidator.Validate(command);
            if (errors.Count > 0) return Invalid(errors);
            try
            {
                var adapter = await repository.SaveDraftAsync(command, cancellationToken);
                return Results.Ok(ToAdapterAdministrationResponse(adapter));
            }
            catch (IntegrationConnectionConcurrencyException exception)
            {
                return Results.Conflict(new
                    { error = "InsuranceConnectorConflict", message = exception.Message });
            }
        });

        group.MapPost("/adapters/{adapterId:guid}/certify", async (Guid adapterId,
            CertifyAdapterRequest request, ITenantContextAccessor tenant, IIdentityResolver identity,
            IInsuranceConnectorCertificationRepository repository,
            IInsuranceConnectorConformanceSessionRepository sessionRepository,
            IInsuranceConnectorEvidenceSigner signer,
            CancellationToken cancellationToken) =>
        {
            var admin = await SaasAdministrationEndpoints.ResolveTenantAdminAsync(
                tenant, identity, cancellationToken);
            if (admin.User is null) return admin.Error!;
            var adapter = await repository.FindAsync(
                tenant.Current.TenantId, adapterId, cancellationToken);
            if (adapter is null) return Results.NotFound();
            if (request.ConformanceSessionId == Guid.Empty)
                return Invalid(["A successful customer-sandbox conformance session is required."]);
            var session = await sessionRepository.FindAsync(tenant.Current.TenantId,
                request.ConformanceSessionId, cancellationToken);
            if (session is null || session.AdapterId != adapterId
                || session.Status != InsuranceConnectorConformanceSessionStatus.Succeeded
                || session.Attestation?.Evidence is null)
                return Invalid(["The selected customer-sandbox session cannot certify this adapter."]);
            var attestation = session.Attestation;
            if (!signer.IsConfigured || !signer.Verify(attestation))
                return Invalid(["Persisted conformance evidence signature is invalid or was signed by an unavailable key."]);
            var evidence = attestation.Evidence;
            if (evidence.AdapterId != adapter.AdapterId
                || session.ConnectionId != adapter.ConnectionId
                || evidence.ConnectionVersion != session.ConnectionVersion
                || evidence.ConnectionVersion is null or < 1
                || !string.Equals(evidence.AdapterCode, adapter.AdapterCode, StringComparison.Ordinal)
                || !string.Equals(evidence.AdapterVersion, adapter.AdapterVersion, StringComparison.Ordinal)
                || !string.Equals(evidence.CustomerSystemProfile, adapter.CustomerSystemProfile,
                    StringComparison.Ordinal)
                || !string.Equals(evidence.ConnectorSubject, adapter.ConnectorSubject,
                    StringComparison.Ordinal)
                || !string.Equals(evidence.ConnectorSubject, session.ConnectorSubject,
                    StringComparison.Ordinal)
                || !string.Equals(evidence.ContractVersion, adapter.ContractVersion,
                    StringComparison.Ordinal)
                || !string.Equals(session.ConformanceSuiteVersion,
                    InsuranceConnectorContract.ConformanceSuiteVersion, StringComparison.Ordinal)
                || evidence.IssuedAt < DateTimeOffset.UtcNow.AddHours(-24)
                || evidence.IssuedAt > DateTimeOffset.UtcNow.AddMinutes(5)
                || evidence.Scenarios.Any(value => !value.Passed)
                || !evidence.Scenarios.Select(value => value.OperationCode)
                    .ToHashSet(StringComparer.Ordinal)
                    .SetEquals(evidence.PassedOperations))
                return Invalid(["Signed conformance evidence does not match this adapter manifest."]);
            var command = new CertifyInsuranceConnectorAdapterCommand(
                adapterId, tenant.Current.TenantId, evidence.PassedOperations,
                evidence.ConformanceSuiteVersion, attestation.EvidenceSha256,
                attestation.Signature, attestation.SigningKeyId, session.ConnectionVersion,
                evidence.ExpiresAt,
                request.ExpectedVersion, admin.User.UserId);
            var errors = InsuranceConnectorCertificationValidator.Validate(
                command, adapter, DateTimeOffset.UtcNow);
            if (errors.Count > 0) return Invalid(errors);
            try
            {
                var certified = await repository.CertifyAsync(command, cancellationToken);
                return Results.Ok(ToAdapterAdministrationResponse(certified));
            }
            catch (IntegrationConnectionConcurrencyException exception)
            {
                return Results.Conflict(new
                    { error = "InsuranceConnectorConflict", message = exception.Message });
            }
        });

        group.MapPost("/adapters/{adapterId:guid}/activate", async (Guid adapterId,
            ActivateAdapterRequest request, ITenantContextAccessor tenant, IIdentityResolver identity,
            IInsuranceConnectorCertificationRepository repository,
            CancellationToken cancellationToken) =>
        {
            var admin = await SaasAdministrationEndpoints.ResolveTenantAdminAsync(
                tenant, identity, cancellationToken);
            if (admin.User is null) return admin.Error!;
            var adapter = await repository.FindAsync(
                tenant.Current.TenantId, adapterId, cancellationToken);
            if (adapter is null) return Results.NotFound();
            var command = new ActivateInsuranceConnectorAdapterCommand(
                adapterId, tenant.Current.TenantId, request.EnableFinancialActions,
                request.BusinessApprovalReference, request.ExpectedVersion, admin.User.UserId);
            var errors = InsuranceConnectorCertificationValidator.Validate(
                command, adapter, DateTimeOffset.UtcNow);
            if (errors.Count > 0) return Invalid(errors);
            try
            {
                var activated = await repository.ActivateAsync(command, cancellationToken);
                return Results.Ok(ToAdapterAdministrationResponse(activated));
            }
            catch (IntegrationConnectionConcurrencyException exception)
            {
                return Results.Conflict(new
                    { error = "InsuranceConnectorConflict", message = exception.Message });
            }
        });

        group.MapPost("/adapters/{adapterId:guid}/suspend", async (Guid adapterId,
            SuspendAdapterRequest request, ITenantContextAccessor tenant, IIdentityResolver identity,
            IInsuranceConnectorCertificationRepository repository,
            CancellationToken cancellationToken) =>
        {
            var admin = await SaasAdministrationEndpoints.ResolveTenantAdminAsync(
                tenant, identity, cancellationToken);
            if (admin.User is null) return admin.Error!;
            if (string.IsNullOrWhiteSpace(request.Reason) || request.Reason.Trim().Length > 2000)
                return Invalid(["A suspension reason is required and cannot exceed 2,000 characters."]);
            try
            {
                var suspended = await repository.SuspendAsync(tenant.Current.TenantId,
                    adapterId, request.ExpectedVersion, request.Reason, admin.User.UserId,
                    cancellationToken);
                return Results.Ok(ToAdapterAdministrationResponse(suspended));
            }
            catch (IntegrationConnectionConcurrencyException exception)
            {
                return Results.Conflict(new
                    { error = "InsuranceConnectorConflict", message = exception.Message });
            }
        });
    }

    private static IResult Invalid(IReadOnlyList<string> errors) => Results.BadRequest(new
    {
        error = "InsuranceConnectorInvalid",
        message = errors[0],
        errors
    });

    private static async ValueTask<InsuranceConnectorConformanceSession>
        FinalizeConformanceSessionAsync(string tenantId, Guid sessionId, string userId,
            IInsuranceConnectorConformanceSessionRepository repository,
            IInsuranceConnectorEvidenceSigner signer, CancellationToken cancellationToken)
    {
        var session = await repository.FindAsync(tenantId, sessionId, cancellationToken)
            ?? throw new InvalidOperationException("Conformance session is unavailable.");
        if (session.Status == InsuranceConnectorConformanceSessionStatus.Failed)
            return session;
        var results = await repository.ListResultsAsync(tenantId, sessionId, cancellationToken);
        if (results.Any(value => value.Status != InsuranceConnectorConformanceJobStatus.Succeeded))
            return await repository.FinalizeAsync(tenantId, sessionId, null,
                "ConformanceJobFailed", userId, cancellationToken);
        var scenarios = new List<InsuranceConnectorConformanceScenario>();
        foreach (var operation in results.Select(value => value.OperationCode)
                     .Distinct(StringComparer.Ordinal).OrderBy(value => value, StringComparer.Ordinal))
        {
            var initial = results.Single(value => value.OperationCode == operation
                && value.ExecutionKind == InsuranceConnectorConformanceExecutionKind.Initial);
            var replay = results.SingleOrDefault(value => value.OperationCode == operation
                && value.ExecutionKind == InsuranceConnectorConformanceExecutionKind.IdempotencyReplay);
            scenarios.Add(InsuranceConnectorConformanceRunner.EvaluateOperation(operation,
                initial.Response!.Value, replay?.Response));
        }
        if (scenarios.Any(value => !value.Passed) || !signer.IsConfigured)
            return await repository.FinalizeAsync(tenantId, sessionId, null,
                signer.IsConfigured ? "ConformanceExpectationFailed" : "ConformanceSigningUnavailable",
                userId, cancellationToken);
        var now = DateTimeOffset.UtcNow;
        var evidence = new InsuranceConnectorConformanceEvidence(session.AdapterId,
            session.AdapterCode, session.AdapterVersion, session.CustomerSystemProfile,
            session.ConnectorSubject, session.ConnectionVersion, session.ContractVersion,
            session.ConformanceSuiteVersion,
            scenarios.Select(value => value.OperationCode).ToArray(), scenarios,
            now, now.AddYears(1));
        return await repository.FinalizeAsync(tenantId, sessionId, signer.Sign(evidence),
            null, userId, cancellationToken);
    }

    private static bool ValidWorkerInstance(string? value) => value is null
        || value.Length is >= 1 and <= 64
        && value.All(character => char.IsAsciiLetterOrDigit(character)
            || character is '-' or '_' or '.');

    private static bool ValidErrorCode(string? value) => !string.IsNullOrWhiteSpace(value)
        && value.Length <= 120 && char.IsAsciiLetter(value[0])
        && value.All(character => char.IsAsciiLetterOrDigit(character)
            || character is '-' or '_' or '.');

    private static string ConformanceWorkerId(string tenantId, string userId, string? instance)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(
            $"{tenantId}\n{userId}\n{instance ?? "default"}"));
        return $"insurance-conformance:{Convert.ToHexString(bytes)[..40].ToLowerInvariant()}";
    }

    private static string ReferenceSandboxWorkerId(
        string tenantId, string userId, string? instance)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(
            $"{tenantId}\n{userId}\n{instance ?? "default"}"));
        return $"insurance-reference:{Convert.ToHexString(bytes)[..40].ToLowerInvariant()}";
    }

    private static async ValueTask<(ApplicationUser? User, IResult? Error)>
        ResolveActiveConnectorAsync(ITenantContextAccessor tenant, IIdentityResolver identity,
            CancellationToken cancellationToken)
    {
        var resolved = await identity.ResolveCurrentUserAsync(tenant.Current, cancellationToken);
        if (!resolved.IsAuthenticated || resolved.User is null)
            return (null, Results.Unauthorized());
        if (!resolved.User.IsActive)
            return (null, Results.Json(new
            {
                error = "InsuranceConformanceConnectorInactive",
                message = "The configured connector identity is inactive."
            }, statusCode: StatusCodes.Status403Forbidden));
        return (resolved.User, null);
    }

    private static async ValueTask<(ApplicationUser? User, IResult? Error)>
        ResolveReferenceSandboxConnectorAsync(
            ITenantContextAccessor tenant,
            IIdentityResolver identity,
            IInsuranceConnectorCertificationRepository adapters,
            CancellationToken cancellationToken)
    {
        var resolved = await identity.ResolveCurrentUserAsync(tenant.Current, cancellationToken);
        if (!resolved.IsAuthenticated || resolved.User is null)
            return (null, Results.Unauthorized());

        // This client-credentials identity is authorized by its active adapter binding. It is not
        // an interactive SaaS member and therefore must not require a licensed tenant membership.
        var connector = resolved.User;
        var authorized = (await adapters.ListAsync(
                tenant.Current.TenantId, cancellationToken))
            .Any(value => value.Status == InsuranceConnectorCertificationStatus.Active
                && value.AdapterCode == ReferenceInsuranceSandboxSettings.AdapterCode
                && MatchesConnectorSubject(connector, value.ConnectorSubject));
        if (authorized) return (connector, null);
        return (null, Results.Json(new
        {
            error = "ReferenceInsuranceSandboxConnectorIdentityMismatch",
            message = "The active identity is not bound to the tenant reference-sandbox adapter."
        }, statusCode: StatusCodes.Status403Forbidden));
    }

    internal static bool MatchesConnectorSubject(
        ApplicationUser user, string? connectorSubject) =>
        !string.IsNullOrWhiteSpace(connectorSubject)
        && (
        string.Equals(user.UserId, connectorSubject, StringComparison.Ordinal)
        || user.ExternalIdentities.Any(identity => string.Equals(
            identity.Subject, connectorSubject, StringComparison.Ordinal)));

    private static ConformanceSessionAdministrationResponse ToAdministrationResponse(
        InsuranceConnectorConformanceSession session) => new(
            session.SessionId, session.TenantId, session.AdapterId, session.ConnectionId,
            session.ConnectionVersion, session.AdapterCode, session.AdapterVersion,
            session.CustomerSystemProfile, session.ConnectorSubject,
            session.ContractVersion, session.ConformanceSuiteVersion, session.Status,
            session.TotalJobs, session.SucceededJobs, session.FailedJobs,
            session.Attestation is null ? null : new(session.Attestation.Evidence,
                session.Attestation.EvidenceSha256, session.Attestation.SigningKeyId),
            session.FailureCode, session.Version, session.CreatedBy, session.CreatedAt,
            session.UpdatedAt, session.CompletedAt);

    private static object ToAdapterAdministrationResponse(InsuranceConnectorAdapter adapter) => new
    {
        adapter.AdapterId,
        adapter.TenantId,
        adapter.ConnectionId,
        adapter.AdapterCode,
        adapter.AdapterVersion,
        adapter.ContractVersion,
        adapter.CustomerSystemProfile,
        adapter.ConnectorSubject,
        adapter.Status,
        adapter.SupportedOperations,
        adapter.CertifiedOperations,
        adapter.ConformanceSuiteVersion,
        adapter.EvidenceSha256,
        adapter.EvidenceSigningKeyId,
        adapter.CertifiedBy,
        adapter.CertifiedAt,
        adapter.CertificationExpiresAt,
        adapter.CertifiedConnectionVersion,
        adapter.FinancialActionsEnabled,
        adapter.BusinessApprovalReference,
        adapter.ActivatedBy,
        adapter.ActivatedAt,
        adapter.Version,
        adapter.CreatedBy,
        adapter.UpdatedBy,
        adapter.CreatedAt,
        adapter.UpdatedAt
    };

    internal sealed record SaveAdapterRequest(
        Guid ConnectionId, string AdapterCode, string AdapterVersion,
        string CustomerSystemProfile, string ConnectorSubject,
        IReadOnlyList<string>? SupportedOperations,
        long? ExpectedVersion);
    internal sealed record ReferenceConformanceRequest(Guid AdapterId);
    internal sealed record ReferenceSandboxProvisionRequest(string? ConnectorSubject);
    internal sealed record ReferenceSandboxJobClaimRequest(
        string? WorkerInstance, int? Take, int? LeaseSeconds);
    internal sealed record ReferenceSandboxJobCompletionRequest(
        string? WorkerInstance, int Attempt, bool Succeeded,
        System.Text.Json.JsonElement? Response, string? ErrorCode, string? ErrorMessage);
    internal sealed record ReferenceSandboxJobResponse(
        Guid JobId, Guid DocumentId, Guid WorkflowInstanceId, Guid NodeId,
        Guid ConnectionId, long ConnectionVersion, string JobKind, string OperationKey,
        System.Text.Json.JsonElement Request, int Attempt, int MaximumAttempts,
        DateTimeOffset LeaseExpiresAt);
    internal sealed record StartConformanceSessionRequest(
        long ExpectedAdapterVersion, int? MaximumAttempts);
    internal sealed record CancelConformanceSessionRequest(long ExpectedVersion);
    internal sealed record ConformanceJobClaimRequest(
        string? WorkerInstance, int? Take, int? LeaseSeconds);
    internal sealed record ConformanceJobCompletionRequest(
        string? WorkerInstance, Guid LeaseId, int Attempt, bool Succeeded,
        System.Text.Json.JsonElement? Response, string? ErrorCode);
    internal sealed record CertifyAdapterRequest(Guid ConformanceSessionId, long ExpectedVersion);
    internal sealed record ActivateAdapterRequest(
        bool EnableFinancialActions, string? BusinessApprovalReference, long ExpectedVersion);
    internal sealed record SuspendAdapterRequest(string Reason, long ExpectedVersion);
    private sealed record ConformanceAttestationAdministrationResponse(
        InsuranceConnectorConformanceEvidence Evidence,
        string EvidenceSha256,
        string SigningKeyId);
    private sealed record ConformanceSessionAdministrationResponse(
        Guid SessionId, string TenantId, Guid AdapterId, Guid ConnectionId,
        long ConnectionVersion, string AdapterCode, string AdapterVersion,
        string CustomerSystemProfile, string ConnectorSubject,
        string ContractVersion, string ConformanceSuiteVersion,
        InsuranceConnectorConformanceSessionStatus Status,
        int TotalJobs, int SucceededJobs, int FailedJobs,
        ConformanceAttestationAdministrationResponse? Attestation,
        string? FailureCode, long Version, string CreatedBy,
        DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt, DateTimeOffset? CompletedAt);
}
