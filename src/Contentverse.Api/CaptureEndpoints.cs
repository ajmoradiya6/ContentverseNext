using Contentverse.Contracts.Jobs;
using Contentverse.Contracts.Queues;
using Contentverse.Modules.Audit;
using Contentverse.Modules.Capture;
using Contentverse.Modules.Configuration;
using Contentverse.Modules.DocumentTypes;
using Contentverse.Modules.Identity;
using Contentverse.Modules.Licensing;
using Contentverse.Modules.Repository;
using Contentverse.Modules.Tenancy;
using Contentverse.Modules.Workflows;
using Contentverse.Platform.Deployment;
using Contentverse.Thumbnailing;
using System.IO.Pipelines;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using ZXing;
using ZXing.Common;

namespace Contentverse.Api;

public static class CaptureEndpoints
{
    private const long MaximumPageBytes = 64L * 1024 * 1024;
    private const int ResumableChunkBytes = 4 * 1024 * 1024;
    private const int MaximumResumableChunkBytes = 8 * 1024 * 1024;
    private const string AgentTokenHeader = "X-Contentverse-Capture-Token";
    private static readonly HashSet<string> SupportedPageMediaTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "image/jpeg", "image/png", "image/tiff", "application/pdf"
    };

    public static IEndpointRouteBuilder MapCaptureEndpoints(this IEndpointRouteBuilder app, IConfiguration configuration)
    {
        var inboxRetentionDays = Math.Clamp(configuration.GetValue<int?>("CaptureInbox:RetentionDays") ?? 30, 1, 365);
        var remoteImportEnabled = configuration.GetValue<bool>("CaptureRemoteImport:Enabled")
            || configuration.GetValue<bool>("CloudImport:Enabled");
        var remoteImportAllowedHosts = configuration.GetSection("CaptureRemoteImport:AllowedHosts").GetChildren()
            .Select(item => item.Value).Where(value => !string.IsNullOrWhiteSpace(value))
            .Concat(configuration.GetSection("CloudImport:AllowedHosts").GetChildren()
                .Select(item => item.Value).Where(value => !string.IsNullOrWhiteSpace(value)))
            .Select(value => value!.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var admin = app.MapGroup("/admin/capture");

        admin.MapGet("/profiles", async (
            ITenantContextAccessor tenant, IIdentityResolver identity, ICaptureRepository capture,
            CancellationToken ct) =>
        {
            var user = await ResolveCaptureManagerAsync(tenant, identity, ct);
            return user is null ? Results.Forbid() : Results.Ok(await capture.ListProfilesAsync(tenant.Current.TenantId, ct));
        });

        admin.MapPost("/profiles", async (
            SaveCaptureProfileRequest request, ITenantContextAccessor tenant, IIdentityResolver identity,
            ICaptureRepository capture, IDocumentTypeRepository documentTypes, IWorkflowRepository workflows,
            IRepositoryWorkspaceRepository workspace, ISaasAdministrationRepository saasAccess,
            DeploymentProfile deployment, IAuditTrail audit, CancellationToken ct) =>
        {
            var user = await ResolveCaptureManagerAsync(tenant, identity, ct);
            if (user is null) return Results.Forbid();
            if (!await DocumentEndpoints.CanAccessRoomAsync(tenant, user, request.RoomId, saasAccess, deployment, ct))
                return Results.Json(new { error = "RoomAccessDenied" }, statusCode: StatusCodes.Status403Forbidden);

            var documentType = (await documentTypes.ListAvailableAsync(tenant.Current.TenantId, request.RoomId, ct))
                .SingleOrDefault(item => item.DocumentTypeId == request.DocumentTypeId);
            if (documentType is null)
                return Results.BadRequest(new { error = "DocumentTypeUnavailable" });
            if (request.FolderId is Guid folderId &&
                await workspace.FindFolderAsync(tenant.Current.TenantId, request.RoomId, folderId, ct) is not { Status: "Active" })
                return Results.BadRequest(new { error = "FolderUnavailable" });
            if (request.WorkflowId is Guid workflowId &&
                !(await workflows.ListDocumentTypeAssignmentsAsync(tenant.Current.TenantId, documentType.DocumentTypeId, ct))
                    .Any(item => item.WorkflowId == workflowId))
                return Results.BadRequest(new { error = "WorkflowUnavailable" });

            var metadata = (request.DefaultMetadata ?? new Dictionary<string, string?>())
                .Select(item => new DocumentMetadataInput(item.Key, item.Value)).ToArray();
            _ = DocumentMetadataValueValidator.Validate(documentType, metadata, requireRequiredFields: false);
            CaptureDestinationPath.ValidatePattern(request.DestinationPathPattern,
                documentType.Fields.Where(field => !field.IsRetired).Select(field => field.FieldKey).ToArray());
            var saved = await capture.SaveProfileAsync(new SaveCaptureProfileCommand(
                request.ProfileId, tenant.Current.TenantId, request.Name, request.SourceKind, request.RoomId,
                request.FolderId, request.DocumentTypeId, request.WorkflowId, request.DocumentNamePattern,
                request.DestinationPathPattern, request.DefaultMetadata, request.ScannerSettings, request.AutomaticProcessingThreshold,
                request.IsEnabled, request.ExpectedRowVersion, user.UserId), ct);
            await audit.AppendAsync(new AuditEvent(Guid.NewGuid(), tenant.Current.TenantId, user.UserId,
                AuditAction.CaptureProfileSaved, "CaptureProfile", saved.ProfileId.ToString(), true, null,
                new Dictionary<string, string>
                {
                    ["roomId"] = saved.RoomId.ToString(),
                    ["documentTypeId"] = saved.DocumentTypeId.ToString(),
                    ["sourceKind"] = saved.SourceKind.ToString()
                }, DateTimeOffset.UtcNow), ct);
            return Results.Ok(saved);
        });

        admin.MapDelete("/profiles/{profileId:guid}", async (
            Guid profileId, long expectedRowVersion, ITenantContextAccessor tenant, IIdentityResolver identity,
            ICaptureRepository capture, IAuditTrail audit, CancellationToken ct) =>
        {
            var user = await ResolveCaptureManagerAsync(tenant, identity, ct);
            if (user is null) return Results.Forbid();
            var profile = await capture.FindProfileAsync(tenant.Current.TenantId, profileId, ct);
            if (profile is null) return Results.NotFound(new { error = "CaptureProfileNotFound" });
            if (!await capture.DeleteProfileAsync(tenant.Current.TenantId, profileId, expectedRowVersion, ct))
                return Results.Conflict(new { error = "CaptureProfileChanged" });
            await audit.AppendAsync(new AuditEvent(Guid.NewGuid(), tenant.Current.TenantId, user.UserId,
                AuditAction.CaptureProfileDeleted, "CaptureProfile", profileId.ToString(), true, null,
                new Dictionary<string, string>
                {
                    ["name"] = profile.Name,
                    ["roomId"] = profile.RoomId.ToString(),
                    ["historyRetained"] = "true"
                }, DateTimeOffset.UtcNow), ct);
            return Results.NoContent();
        });

        admin.MapGet("/health", async (
            ITenantContextAccessor tenant, IIdentityResolver identity, ICaptureRepository capture,
            CancellationToken ct) =>
        {
            var user = await ResolveCaptureManagerAsync(tenant, identity, ct);
            return user is null ? Results.Forbid() : Results.Ok(await capture.GetHealthAsync(tenant.Current.TenantId, ct));
        });

        // Customers receive only task availability, never vendor monitoring details or other tenants' queues.
        admin.MapGet("/processing-availability", async (
            ITenantContextAccessor tenant, IIdentityResolver identity,
            IVendorServiceHealthRepository serviceHealth, CancellationToken ct) =>
        {
            var user = await ResolveCaptureManagerAsync(tenant, identity, ct);
            if (user is null) return Results.Forbid();
            var snapshot = await serviceHealth.GetAsync(
                [new("worker-batch-scanning", "Batch Scanning Worker", "Capture")],
                DateTimeOffset.UtcNow, TimeSpan.FromSeconds(45), ct);
            return Results.Ok(new { available = snapshot.Services.Any(service =>
                service.ServiceKey == "worker-batch-scanning" && service.Status == VendorServiceStatus.Healthy) });
        });

        admin.MapGet("/watches", async (
            ITenantContextAccessor tenant, IIdentityResolver identity, ICaptureRepository capture,
            CancellationToken ct) =>
        {
            var user = await ResolveCaptureManagerAsync(tenant, identity, ct);
            return user is null ? Results.Forbid() : Results.Ok(await capture.ListWatchEnrollmentsAsync(tenant.Current.TenantId, ct));
        });

        admin.MapPost("/watches/enroll/{profileId:guid}", async (
            Guid profileId, ITenantContextAccessor tenant, IIdentityResolver identity, ICaptureRepository capture,
            ISaasAdministrationRepository saasAccess, DeploymentProfile deployment, IAuditTrail audit,
            CancellationToken ct) =>
        {
            var user = await ResolveCaptureManagerAsync(tenant, identity, ct);
            if (user is null) return Results.Forbid();
            var profile = await capture.FindProfileAsync(tenant.Current.TenantId, profileId, ct);
            if (profile is not { IsEnabled: true, SourceKind: CaptureSourceKind.WatchedFolder })
                return Results.BadRequest(new { error = "WatchedFolderProfileRequired" });
            if (!await DocumentEndpoints.CanAccessRoomAsync(tenant, user, profile.RoomId, saasAccess, deployment, ct))
                return Results.Json(new { error = "RoomAccessDenied" }, statusCode: StatusCodes.Status403Forbidden);
            _ = CaptureWatchedFolderSettings.From(profile.ScannerSettings);
            var watchId = Guid.NewGuid();
            var token = CaptureSecurity.CreateAgentToken();
            var enrolled = await capture.EnrollWatchAsync(watchId, tenant.Current.TenantId, profileId,
                CaptureSecurity.HashAgentToken(token), user.UserId, ct);
            await audit.AppendAsync(new AuditEvent(Guid.NewGuid(), tenant.Current.TenantId, user.UserId,
                AuditAction.CaptureWatchEnrolled, "CaptureWatchEnrollment", watchId.ToString(), true, null,
                new Dictionary<string, string> { ["profileId"] = profileId.ToString() }, DateTimeOffset.UtcNow), ct);
            return Results.Created($"/admin/capture/watches/{watchId}", new
            {
                enrollment = enrolled,
                launchUri = $"contentverse-capture://watch/{watchId:N}?token={Uri.EscapeDataString(token)}"
            });
        });

        admin.MapDelete("/watches/{watchId:guid}", async (
            Guid watchId, ITenantContextAccessor tenant, IIdentityResolver identity, ICaptureRepository capture,
            IAuditTrail audit, CancellationToken ct) =>
        {
            var user = await ResolveCaptureManagerAsync(tenant, identity, ct);
            if (user is null) return Results.Forbid();
            if (!await capture.DisableWatchAsync(watchId, tenant.Current.TenantId, ct)) return Results.NotFound();
            await audit.AppendAsync(new AuditEvent(Guid.NewGuid(), tenant.Current.TenantId, user.UserId,
                AuditAction.CaptureWatchDisabled, "CaptureWatchEnrollment", watchId.ToString(), true, null,
                new Dictionary<string, string>(), DateTimeOffset.UtcNow), ct);
            return Results.NoContent();
        });

        admin.MapGet("/exceptions", async (
            int? limit, ITenantContextAccessor tenant, IIdentityResolver identity, ICaptureRepository capture,
            CancellationToken ct) =>
        {
            var user = await ResolveCaptureManagerAsync(tenant, identity, ct);
            return user is null
                ? Results.Forbid()
                : Results.Ok(await capture.ListReviewSessionsAsync(tenant.Current.TenantId, limit ?? 100, ct));
        });

        admin.MapGet("/active", async (
            int? limit, ITenantContextAccessor tenant, IIdentityResolver identity,
            ICaptureRepository capture, CancellationToken ct) =>
        {
            var user = await ResolveCaptureManagerAsync(tenant, identity, ct);
            if (user is null) return Results.Forbid();
            var sessions = await capture.ListActiveSessionsAsync(tenant.Current.TenantId, limit ?? 100, ct);
            var progress = (await capture.ListProcessingProgressAsync(tenant.Current.TenantId,
                    sessions.Select(item => item.SessionId).ToArray(), ct))
                .ToDictionary(item => item.SessionId);
            return Results.Ok(sessions.Select(session => new ActiveCaptureSession(session,
                progress.GetValueOrDefault(session.SessionId) ?? new CaptureProcessingProgress(
                    session.SessionId, session.TenantId, session.Status.ToString(), null, 0,
                    session.ExpectedPageCount ?? session.PageCount, session.UpdatedAt))));
        });

        admin.MapGet("/workbench", async (
            int? limit, ITenantContextAccessor tenant, IIdentityResolver identity,
            ICaptureRepository capture, CancellationToken ct) =>
        {
            var user = await ResolveCaptureManagerAsync(tenant, identity, ct);
            if (user is null) return Results.Forbid();
            var sessions = await capture.ListWorkbenchSessionsAsync(tenant.Current.TenantId, limit ?? 200, ct);
            var progress = (await capture.ListProcessingProgressAsync(tenant.Current.TenantId,
                    sessions.Select(item => item.SessionId).ToArray(), ct))
                .ToDictionary(item => item.SessionId);
            return Results.Ok(sessions.Select(session => new ActiveCaptureSession(session,
                progress.GetValueOrDefault(session.SessionId) ?? new CaptureProcessingProgress(
                    session.SessionId, session.TenantId, session.Status.ToString(), null, 0,
                    session.ExpectedPageCount ?? session.PageCount, session.UpdatedAt))));
        });

        admin.MapGet("/inbox", async (
            int? limit, ITenantContextAccessor tenant, IIdentityResolver identity,
            ICaptureRepository capture, CancellationToken ct) =>
        {
            var user = await ResolveCaptureManagerAsync(tenant, identity, ct);
            if (user is null) return Results.Forbid();
            var sessions = await capture.ListInboxSessionsAsync(tenant.Current.TenantId, limit ?? 200, ct);
            var profiles = (await capture.ListProfilesAsync(tenant.Current.TenantId, ct))
                .ToDictionary(item => item.ProfileId, item => item.Name);
            var items = new List<CaptureInboxItem>(sessions.Count);
            foreach (var entry in sessions)
            {
                var session = entry.Session;
                var pages = await capture.ListPagesAsync(session.TenantId, session.SessionId, ct);
                var sourceName = session.ScannerSettings.GetValueOrDefault(CaptureSessionSettings.SourceFolderName)
                    ?? pages.FirstOrDefault()?.FileName
                    ?? session.SourceKind.ToString();
                items.Add(new CaptureInboxItem(session,
                    profiles.GetValueOrDefault(session.ProfileId) ?? "Quick Scan",
                    sourceName,
                    pages.Select(page => new CaptureInboxPage(page.PageId, page.Ordinal, page.FileName,
                        page.MediaType, page.PlaintextSizeBytes, page.CapturedAt)).ToArray(),
                    session.ScannerSettings.TryGetValue(CaptureSessionSettings.InboxHeld, out var held)
                        && bool.TryParse(held, out var isHeld) && isHeld,
                    entry.RetainUntil));
            }
            return Results.Ok(items);
        });

        admin.MapGet("/manifests", async (
            int? limit, ITenantContextAccessor tenant, IIdentityResolver identity,
            ICaptureManifestRepository manifests, CancellationToken ct) =>
        {
            var user = await ResolveCaptureManagerAsync(tenant, identity, ct);
            return user is null ? Results.Forbid() : Results.Ok(await manifests.ListManifestBatchesAsync(
                tenant.Current.TenantId, limit ?? 100, ct));
        });

        admin.MapGet("/manifests/{manifestBatchId:guid}", async (
            Guid manifestBatchId, ITenantContextAccessor tenant, IIdentityResolver identity,
            ICaptureManifestRepository manifests, CancellationToken ct) =>
        {
            var user = await ResolveCaptureManagerAsync(tenant, identity, ct);
            if (user is null) return Results.Forbid();
            var batch = await manifests.FindManifestBatchAsync(tenant.Current.TenantId, manifestBatchId, ct);
            return batch is null ? Results.NotFound() : Results.Ok(new
            {
                batch,
                items = await manifests.ListManifestItemsAsync(tenant.Current.TenantId, manifestBatchId, ct)
            });
        });

        admin.MapPost("/manifests", async (
            CreateCaptureManifestBatchRequest request, ITenantContextAccessor tenant, IIdentityResolver identity,
            ICaptureManifestRepository manifests, IDocumentTypeRepository documentTypes,
            ISaasAdministrationRepository saasAccess, DeploymentProfile deployment, IAuditTrail audit,
            CancellationToken ct) =>
        {
            var user = await ResolveCaptureManagerAsync(tenant, identity, ct);
            if (user is null) return Results.Forbid();
            if (request.SchemaVersion != "1.0" || !ValidManifestIdentifier(request.ExternalBatchId, 120) ||
                request.Documents is not { Count: > 0 and <= 10000 })
                return Results.BadRequest(new { error = "CaptureManifestInvalid" });
            if (!await DocumentEndpoints.CanAccessRoomAsync(tenant, user, request.RoomId, saasAccess, deployment, ct))
                return Results.Json(new { error = "RoomAccessDenied" }, statusCode: StatusCodes.Status403Forbidden);
            var availableTypes = (await documentTypes.ListAvailableAsync(tenant.Current.TenantId, request.RoomId, ct))
                .ToDictionary(item => item.DocumentTypeId);
            var distinctDocumentTypes = request.Documents.Select(item => item.DocumentTypeId).Distinct().ToArray();
            var commonDocumentTypeId = distinctDocumentTypes.Length == 1 ? distinctDocumentTypes[0] : (Guid?)null;
            if (distinctDocumentTypes.Any(documentTypeId => !availableTypes.ContainsKey(documentTypeId)))
                return Results.BadRequest(new { error = "DocumentTypeUnavailable" });
            if (request.DocumentTypeId != commonDocumentTypeId ||
                request.Documents.Select(item => item.ExternalDocumentId).Distinct(StringComparer.OrdinalIgnoreCase).Count() != request.Documents.Count ||
                request.Documents.Sum(item => (long)(item.FileReferences?.Count ?? 0)) > 10000)
                return Results.BadRequest(new { error = "CaptureManifestDocumentsInvalid" });
            var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var definitions = new List<CaptureManifestDocumentDefinition>(request.Documents.Count);
            try
            {
                for (var index = 0; index < request.Documents.Count; index++)
                {
                    var item = request.Documents[index];
                    if (!ValidManifestIdentifier(item.ExternalDocumentId, 200) ||
                        !ValidManifestIdentifier(item.DocumentName, 255) ||
                        item.DocumentName.IndexOfAny(['/', '\\']) >= 0 ||
                        item.FileReferences is not { Count: > 0 and <= 10000 })
                        return Results.BadRequest(new { error = "CaptureManifestDocumentInvalid", document = index + 1 });
                    foreach (var path in item.FileReferences)
                        if (!SafeManifestRelativePath(path) || !paths.Add(path.Replace('\\', '/')))
                            return Results.BadRequest(new { error = "CaptureManifestFileReferenceInvalid", document = index + 1 });
                    var metadata = item.IndexFields ?? new Dictionary<string, string?>();
                    _ = DocumentMetadataValueValidator.Validate(availableTypes[item.DocumentTypeId],
                        metadata.Select(value => new DocumentMetadataInput(value.Key, value.Value)).ToArray(),
                        requireRequiredFields: false);
                    definitions.Add(new CaptureManifestDocumentDefinition(item.ExternalDocumentId.Trim(), index + 1,
                        item.DocumentName.Trim(), item.DocumentTypeId, metadata,
                        item.FileReferences.Select(path => path.Replace('\\', '/')).ToArray()));
                }
            }
            catch (Exception exception) when (exception is DocumentMetadataValidationException or ArgumentException)
            {
                return Results.BadRequest(new { error = "CaptureManifestMetadataInvalid", message = exception.Message });
            }
            var created = await manifests.CreateManifestBatchAsync(new CreateCaptureManifestBatchCommand(
                Guid.NewGuid(), tenant.Current.TenantId, request.ExternalBatchId.Trim(), request.SchemaVersion,
                request.RoomId, commonDocumentTypeId, user.UserId, definitions), ct);
            if (!created.AlreadyExisted)
                await audit.AppendAsync(new AuditEvent(Guid.NewGuid(), tenant.Current.TenantId, user.UserId,
                    AuditAction.CaptureManifestBatchCreated, "CaptureManifestBatch", created.Batch.ManifestBatchId.ToString(),
                    true, null, new Dictionary<string, string>
                    {
                        ["hasExternalBatchId"] = "True",
                        ["documentCount"] = created.Batch.DocumentCount.ToString(),
                        ["fileCount"] = created.Batch.FileCount.ToString()
                    }, DateTimeOffset.UtcNow), ct);
            return Results.Ok(created);
        });

        admin.MapPost("/exceptions/{sessionId:guid}/approve", async (
            Guid sessionId, ITenantContextAccessor tenant, IIdentityResolver identity, ICaptureRepository capture,
            IDocumentJobQueue jobs, IAuditTrail audit, CancellationToken ct) =>
        {
            var user = await ResolveCaptureManagerAsync(tenant, identity, ct);
            if (user is null) return Results.Forbid();
            var session = await capture.ApproveReviewAsync(tenant.Current.TenantId, sessionId, ct);
            var job = new DocumentProcessingJob(Guid.NewGuid(), session.TenantId, user.UserId,
                DocumentJobType.BatchScanImport, sessionId.ToString("N"), null,
                new Dictionary<string, string>
                {
                    ["captureSessionId"] = sessionId.ToString()
                }, DateTimeOffset.UtcNow, Priority: 50);
            await jobs.EnqueueAsync(job, ct);
            await audit.AppendAsync(new AuditEvent(Guid.NewGuid(), session.TenantId, user.UserId,
                AuditAction.CaptureSessionReviewApproved, "CaptureSession", sessionId.ToString(), true, null,
                new Dictionary<string, string>
                {
                    ["jobId"] = job.JobId.ToString(),
                    ["confidence"] = session.AutomationConfidence?.ToString("0.0000") ?? string.Empty
                }, DateTimeOffset.UtcNow), ct);
            return Results.Accepted($"/api/capture/sessions/{sessionId}", session);
        });

        admin.MapPost("/exceptions/{sessionId:guid}/resolve", async (
            Guid sessionId, ResolveCaptureReviewRequest request, ITenantContextAccessor tenant,
            IIdentityResolver identity, ICaptureRepository capture, IDocumentTypeRepository documentTypes,
            IDocumentJobQueue jobs, IAuditTrail audit, CancellationToken ct) =>
        {
            var user = await ResolveCaptureManagerAsync(tenant, identity, ct);
            if (user is null) return Results.Forbid();
            var session = await capture.FindSessionAsync(tenant.Current.TenantId, sessionId, ct);
            if (session is not { Status: CaptureSessionStatus.NeedsReview })
                return Results.BadRequest(new { error = "CaptureSessionNotInReview" });
            var candidates = await capture.ListCandidatesAsync(tenant.Current.TenantId, sessionId, ct);
            var mixedDocumentTypes = CaptureSessionSettings.UsesMixedDocumentTypes(session.ScannerSettings);
            IReadOnlyList<CaptureDocumentTypeSnapshot> snapshots;
            try
            {
                snapshots = mixedDocumentTypes
                    ? CaptureDocumentTypeClassificationSettings.Snapshots(session.ScannerSettings)
                    : [new CaptureDocumentTypeSnapshot(session.DocumentTypeId, session.DocumentTypeRowVersion,
                        string.Empty, string.Empty, session.WorkflowId, session.WorkflowVersionNumber)];
            }
            catch (CaptureStateException)
            {
                return Results.BadRequest(new { error = "DocumentTypeSnapshotUnavailable" });
            }
            var availableTypes = (await documentTypes.ListAvailableAsync(tenant.Current.TenantId, session.RoomId, ct))
                .ToDictionary(item => item.DocumentTypeId);
            var frozenTypes = new Dictionary<Guid, DocumentTypeDefinition>();
            foreach (var snapshot in snapshots)
            {
                if (!availableTypes.TryGetValue(snapshot.DocumentTypeId, out var definition) ||
                    definition.RowVersion != snapshot.RowVersion)
                    return Results.BadRequest(new { error = "DocumentTypeSnapshotUnavailable" });
                frozenTypes[definition.DocumentTypeId] = definition;
            }
            if (request.Candidates is null)
                return Results.BadRequest(new { error = "CandidateCorrectionsRequired" });
            if (request.Candidates.Any(item => item.CandidateOrdinal <= 0 || item.Metadata is null))
                return Results.BadRequest(new { error = "CandidateCorrectionsInvalid" });
            if (request.Candidates.Select(item => item.CandidateOrdinal).Distinct().Count() != request.Candidates.Count)
                return Results.BadRequest(new { error = "CandidateCorrectionsDuplicated" });
            var corrections = request.Candidates.ToDictionary(item => item.CandidateOrdinal);
            if (corrections.Keys.Any(ordinal => candidates.All(candidate => candidate.Ordinal != ordinal)))
                return Results.BadRequest(new { error = "CaptureCandidateUnavailable" });

            foreach (var candidate in candidates.Where(item => item.Status == CaptureCandidateStatus.Detected))
            {
                corrections.TryGetValue(candidate.Ordinal, out var correction);
                var selectedTypeId = correction?.DocumentTypeId ?? candidate.DocumentTypeId ?? session.DocumentTypeId;
                if (!frozenTypes.TryGetValue(selectedTypeId, out var documentType))
                    return Results.BadRequest(new { error = "CaptureCandidateDocumentTypeInvalid", candidateOrdinal = candidate.Ordinal });
                var merged = new Dictionary<string, string?>(candidate.ExtractedMetadata, StringComparer.OrdinalIgnoreCase);
                if (correction is not null)
                    foreach (var value in correction.Metadata) merged[value.Key] = value.Value;
                _ = DocumentMetadataValueValidator.Validate(documentType,
                    merged.Select(item => new DocumentMetadataInput(item.Key, item.Value)).ToArray());
                _ = CaptureDestinationPath.Resolve(session.DestinationPathPattern, merged);
                await capture.RecordCandidateClassificationAsync(tenant.Current.TenantId, sessionId,
                    candidate.Ordinal, documentType.DocumentTypeId, documentType.RowVersion, 1m,
                    System.Text.Json.JsonSerializer.Serialize(new
                    {
                        source = "Reviewer",
                        reviewerUserId = user.UserId,
                        documentTypeId = documentType.DocumentTypeId,
                        documentType.TypeCode,
                        reviewedAt = DateTimeOffset.UtcNow
                    }), ct);
            }
            foreach (var correction in request.Candidates)
                await capture.SaveCandidateMetadataOverridesAsync(tenant.Current.TenantId, sessionId,
                    correction.CandidateOrdinal, correction.Metadata, ct);

            var queued = await capture.ApproveReviewAsync(tenant.Current.TenantId, sessionId, ct);
            var job = new DocumentProcessingJob(Guid.NewGuid(), queued.TenantId, user.UserId,
                DocumentJobType.BatchScanImport, sessionId.ToString("N"), null,
                new Dictionary<string, string>
                {
                    ["captureSessionId"] = sessionId.ToString()
                }, DateTimeOffset.UtcNow, Priority: 50);
            await jobs.EnqueueAsync(job, ct);
            await audit.AppendAsync(new AuditEvent(Guid.NewGuid(), queued.TenantId, user.UserId,
                AuditAction.CaptureSessionReviewResolved, "CaptureSession", sessionId.ToString(), true, null,
                new Dictionary<string, string>
                {
                    ["jobId"] = job.JobId.ToString(),
                    ["correctedCandidateCount"] = request.Candidates.Count.ToString()
                }, DateTimeOffset.UtcNow), ct);
            return Results.Accepted($"/api/capture/sessions/{sessionId}", queued);
        });

        admin.RequireAuthorizationIfKeycloak(configuration);

        var captureApi = app.MapGroup("/api/capture");
        captureApi.MapGet("/separator-sheet/{profileId:guid}", async (
            Guid profileId, ITenantContextAccessor tenant, IIdentityResolver identity,
            ICaptureRepository capture, IDocumentTypeRepository documentTypes,
            ISaasAdministrationRepository saasAccess, DeploymentProfile deployment, CancellationToken ct) =>
        {
            var user = await ResolveCaptureManagerAsync(tenant, identity, ct);
            if (user is null) return Results.Forbid();
            var profile = await capture.FindProfileAsync(tenant.Current.TenantId, profileId, ct);
            if (profile is null) return Results.NotFound(new { error = "CaptureProfileNotFound" });
            if (!await DocumentEndpoints.CanAccessRoomAsync(tenant, user, profile.RoomId, saasAccess, deployment, ct))
                return Results.Json(new { error = "RoomAccessDenied" }, statusCode: StatusCodes.Status403Forbidden);
            var documentType = await documentTypes.FindAsync(tenant.Current.TenantId, profile.DocumentTypeId, ct);
            if (documentType is null) return Results.NotFound(new { error = "DocumentTypeNotFound" });
            var html = BuildSeparatorSheetHtml(profile, documentType.TypeCode, documentType.Name);
            return Results.Text(html, "text/html; charset=utf-8", Encoding.UTF8,
                StatusCodes.Status200OK);
        });
        captureApi.MapPost("/sessions", async (
            CreateCaptureSessionRequest request, ITenantContextAccessor tenant, IIdentityResolver identity,
            ICaptureRepository capture, ICaptureManifestRepository manifests, IDocumentTypeRepository documentTypes, IWorkflowRepository workflows,
            IRepositoryWorkspaceRepository workspace, ISaasAdministrationRepository saasAccess,
            DeploymentProfile deployment, IAuditTrail audit,
            CancellationToken ct) =>
        {
            var user = await ResolveCaptureManagerAsync(tenant, identity, ct);
            if (user is null) return Results.Forbid();
            if (request.ExpectedPageCount is <= 0 or > 10000)
                return Results.BadRequest(new { error = "ExpectedPageCountInvalid" });
            CaptureProfile? profile;
            var isQuickScan = request.ProfileId is null;
            if (request.ProfileId is Guid profileId)
            {
                if (request.Configuration is not null)
                    return Results.BadRequest(new { error = "CaptureConfigurationAmbiguous" });
                profile = await capture.FindProfileAsync(tenant.Current.TenantId, profileId, ct);
                if (profile is not { IsEnabled: true }) return Results.NotFound();
            }
            else
            {
                var configuration = request.Configuration;
                if (configuration is null)
                    return Results.BadRequest(new { error = "CaptureConfigurationRequired" });
                if (configuration.ProfileId is not null || configuration.ExpectedRowVersion is not null ||
                    configuration.SourceKind is CaptureSourceKind.WatchedFolder or CaptureSourceKind.Email or CaptureSourceKind.Api)
                    return Results.BadRequest(new { error = "QuickCaptureConfigurationInvalid" });
                if (!await DocumentEndpoints.CanAccessRoomAsync(tenant, user, configuration.RoomId, saasAccess, deployment, ct))
                    return Results.Json(new { error = "RoomAccessDenied" }, statusCode: StatusCodes.Status403Forbidden);
                var configuredType = (await documentTypes.ListAvailableAsync(
                        tenant.Current.TenantId, configuration.RoomId, ct))
                    .SingleOrDefault(item => item.DocumentTypeId == configuration.DocumentTypeId);
                if (configuredType is null) return Results.BadRequest(new { error = "DocumentTypeUnavailable" });
                if (configuration.FolderId is Guid configuredFolderId &&
                    await workspace.FindFolderAsync(tenant.Current.TenantId, configuration.RoomId, configuredFolderId, ct)
                        is not { Status: "Active" })
                    return Results.BadRequest(new { error = "FolderUnavailable" });
                if (configuration.WorkflowId is Guid configuredWorkflowId &&
                    !(await workflows.ListDocumentTypeAssignmentsAsync(tenant.Current.TenantId,
                        configuration.DocumentTypeId, ct)).Any(item => item.WorkflowId == configuredWorkflowId))
                    return Results.BadRequest(new { error = "WorkflowUnavailable" });
                try
                {
                    _ = DocumentMetadataValueValidator.Validate(configuredType,
                        (configuration.DefaultMetadata ?? new Dictionary<string, string?>())
                            .Select(item => new DocumentMetadataInput(item.Key, item.Value)).ToArray(),
                        requireRequiredFields: false);
                    CaptureDestinationPath.ValidatePattern(configuration.DestinationPathPattern,
                        configuredType.Fields.Where(field => !field.IsRetired).Select(field => field.FieldKey).ToArray());
                    profile = await capture.SaveProfileAsync(new SaveCaptureProfileCommand(
                        null, tenant.Current.TenantId, $"__quick_scan__:{user.UserId}:{Guid.NewGuid():N}",
                        configuration.SourceKind, configuration.RoomId, configuration.FolderId,
                        configuration.DocumentTypeId, configuration.WorkflowId, configuration.DocumentNamePattern,
                        configuration.DestinationPathPattern, configuration.DefaultMetadata, configuration.ScannerSettings,
                        configuration.AutomaticProcessingThreshold, true, null, user.UserId), ct);
                }
                catch (Exception exception) when (exception is ArgumentException or DocumentMetadataValidationException)
                {
                    return Results.BadRequest(new { error = "QuickCaptureConfigurationInvalid", message = exception.Message });
                }
            }
            if (request.SourceMetadata is { Count: > 0 } && string.IsNullOrWhiteSpace(request.SourceFolderName))
                return Results.BadRequest(new { error = "SourceMetadataRequiresFolderImport" });
            if ((request.SourceBatchId is not null || request.ExternalDocumentId is not null) &&
                (string.IsNullOrWhiteSpace(request.SourceBatchId) || string.IsNullOrWhiteSpace(request.ExternalDocumentId)))
                return Results.BadRequest(new { error = "ManifestIdentityIncomplete" });
            if (request.SourceBatchId is not null &&
                (!ValidManifestIdentifier(request.SourceBatchId, 120) || !ValidManifestIdentifier(request.ExternalDocumentId!, 200)))
                return Results.BadRequest(new { error = "ManifestIdentityInvalid" });
            var sessionProfile = profile;
            if (request.ScannerSettings is { Count: > 0 })
            {
                if (!request.InteractiveReview)
                    return Results.BadRequest(new { error = "ScannerSettingsRequireInteractiveCapture" });
                try
                {
                    var settings = new Dictionary<string, string>(sessionProfile.ScannerSettings,
                        StringComparer.OrdinalIgnoreCase);
                    foreach (var setting in ValidateScannerSettings(request.ScannerSettings))
                        settings[setting.Key] = setting.Value;
                    sessionProfile = sessionProfile with { ScannerSettings = settings };
                }
                catch (ArgumentException exception)
                {
                    return Results.BadRequest(new { error = "ScannerSettingsInvalid", message = exception.Message });
                }
            }
            if (!string.IsNullOrWhiteSpace(request.SourceFolderName) ||
                !string.IsNullOrWhiteSpace(request.GroupingMode) ||
                !string.IsNullOrWhiteSpace(request.SourceRelativePath))
            {
                if (!string.Equals(request.GroupingMode, CaptureSessionSettings.SingleDocumentGrouping,
                        StringComparison.OrdinalIgnoreCase) ||
                    string.IsNullOrWhiteSpace(request.SourceFolderName))
                    return Results.BadRequest(new { error = "FolderImportSettingsInvalid" });
                var sourceFolderName = request.SourceFolderName.Trim();
                var sourceRelativePath = request.SourceRelativePath?.Trim() ?? sourceFolderName;
                if (sourceFolderName.Length > 255 || sourceRelativePath.Length > 1000 ||
                    sourceFolderName.Any(char.IsControl) || sourceFolderName.IndexOfAny(['/', '\\', '\0']) >= 0 ||
                    sourceRelativePath.Any(char.IsControl) || sourceRelativePath.Contains('\0'))
                    return Results.BadRequest(new { error = "FolderImportPathInvalid" });
                var settings = new Dictionary<string, string>(profile.ScannerSettings, StringComparer.OrdinalIgnoreCase)
                {
                    [CaptureSessionSettings.GroupingMode] = CaptureSessionSettings.SingleDocumentGrouping,
                    [CaptureSessionSettings.SourceFolderName] = sourceFolderName,
                    [CaptureSessionSettings.SourceRelativePath] = sourceRelativePath
                };
                if (request.SourceBatchId is not null)
                {
                    settings[CaptureSessionSettings.SourceBatchId] = request.SourceBatchId.Trim();
                    settings[CaptureSessionSettings.ExternalDocumentId] = request.ExternalDocumentId!.Trim();
                }
                sessionProfile = profile with
                {
                    DocumentNamePattern = "{sourceFolderName}",
                    ScannerSettings = settings
                };
            }
            if (request.InteractiveReview)
            {
                var settings = new Dictionary<string, string>(sessionProfile.ScannerSettings, StringComparer.OrdinalIgnoreCase)
                {
                    [CaptureSessionSettings.InteractiveReview] = bool.TrueString,
                    [CaptureSessionSettings.AcquisitionComplete] = bool.FalseString
                };
                sessionProfile = sessionProfile with { ScannerSettings = settings };
            }
            if (!await DocumentEndpoints.CanAccessRoomAsync(tenant, user, profile.RoomId, saasAccess, deployment, ct))
                return Results.Json(new { error = "RoomAccessDenied" }, statusCode: StatusCodes.Status403Forbidden);
            var availableDocumentTypes = await documentTypes.ListAvailableAsync(
                tenant.Current.TenantId, profile.RoomId, ct);
            var documentType = availableDocumentTypes
                .SingleOrDefault(item => item.DocumentTypeId == profile.DocumentTypeId);
            if (documentType is null) return Results.BadRequest(new { error = "DocumentTypeUnavailable" });
            CaptureManifestItem? manifestItem = null;
            if (request.ManifestBatchId is Guid manifestBatchId)
            {
                if (string.IsNullOrWhiteSpace(request.ExternalDocumentId))
                    return Results.BadRequest(new { error = "ManifestIdentityIncomplete" });
                var manifestBatch = await manifests.FindManifestBatchAsync(tenant.Current.TenantId, manifestBatchId, ct);
                manifestItem = await manifests.FindManifestItemAsync(tenant.Current.TenantId, manifestBatchId,
                    request.ExternalDocumentId.Trim(), ct);
                if (manifestBatch is null || manifestItem is null || manifestItem.SessionId is not null ||
                    manifestBatch.RoomId != profile.RoomId || manifestItem.DocumentTypeId != profile.DocumentTypeId ||
                    manifestItem.FileCount != request.ExpectedPageCount)
                    return Results.Conflict(new { error = "ManifestItemUnavailable" });
            }
            else if (!string.IsNullOrWhiteSpace(request.ExternalDocumentId))
                return Results.BadRequest(new { error = "ManifestIdentityIncomplete" });

            if (!string.IsNullOrWhiteSpace(request.SourceFolderName))
            {
                try
                {
                    var primaryFolderFields = documentType.Fields
                        .Where(field => !field.IsRetired && field.FieldType != DocumentMetadataFieldType.AutoSequence)
                        .ToDictionary(field => field.FieldKey, StringComparer.OrdinalIgnoreCase);
                    IEnumerable<string> allowedFieldKeys = primaryFolderFields.Keys;
                    if (CaptureSessionSettings.UsesMixedDocumentTypes(sessionProfile.ScannerSettings))
                    {
                        var commonKeys = allowedFieldKeys.ToHashSet(StringComparer.OrdinalIgnoreCase);
                        foreach (var eligibleType in availableDocumentTypes.Where(item => item.DocumentTypeId != documentType.DocumentTypeId))
                            commonKeys.IntersectWith(eligibleType.Fields.Where(field => !field.IsRetired &&
                                field.FieldType != DocumentMetadataFieldType.AutoSequence &&
                                primaryFolderFields.TryGetValue(field.FieldKey, out var primaryField) &&
                                primaryField.FieldType == field.FieldType).Select(field => field.FieldKey));
                        allowedFieldKeys = commonKeys;
                    }
                    var mapped = CaptureFolderImportSettings.ResolveMetadata(profile.ScannerSettings,
                        request.SourceRelativePath?.Trim() ?? request.SourceFolderName.Trim(), allowedFieldKeys);
                    var sidecar = NormalizeSourceMetadata(documentType, request.SourceMetadata, allowedFieldKeys);
                    if (mapped.Count > 0 || sidecar.Count > 0)
                    {
                        var metadata = new Dictionary<string, string?>(sessionProfile.DefaultMetadata,
                            StringComparer.OrdinalIgnoreCase);
                        foreach (var item in mapped) metadata[item.Key] = item.Value;
                        // Explicit source-system metadata is authoritative over folder mapping and OCR.
                        foreach (var item in sidecar) metadata[item.Key] = item.Value;
                        sessionProfile = sessionProfile with { DefaultMetadata = metadata };
                    }
                }
                catch (Exception exception) when (exception is ArgumentException or DocumentMetadataValidationException)
                {
                    return Results.BadRequest(new { error = "FolderSourceMetadataInvalid", message = exception.Message });
                }
            }

            int? workflowVersion = null;
            if (profile.WorkflowId is Guid workflowId)
            {
                var assignment = (await workflows.ListDocumentTypeAssignmentsAsync(
                    tenant.Current.TenantId, profile.DocumentTypeId, ct)).SingleOrDefault(item => item.WorkflowId == workflowId);
                if (assignment is null) return Results.BadRequest(new { error = "WorkflowUnavailable" });
                workflowVersion = assignment.WorkflowVersionNumber;
            }

            if (CaptureSessionSettings.UsesMixedDocumentTypes(sessionProfile.ScannerSettings))
            {
                var snapshots = new List<CaptureDocumentTypeSnapshot>(availableDocumentTypes.Count);
                foreach (var eligibleType in availableDocumentTypes)
                {
                    var selectedWorkflowId = eligibleType.DocumentTypeId == profile.DocumentTypeId
                        ? profile.WorkflowId
                        : eligibleType.DefaultWorkflowId;
                    int? selectedWorkflowVersion = eligibleType.DocumentTypeId == profile.DocumentTypeId
                        ? workflowVersion
                        : null;
                    if (selectedWorkflowId is Guid otherWorkflowId && selectedWorkflowVersion is null)
                        selectedWorkflowVersion = (await workflows.ListDocumentTypeAssignmentsAsync(
                            tenant.Current.TenantId, eligibleType.DocumentTypeId, ct))
                            .Where(item => item.WorkflowId == otherWorkflowId)
                            .Select(item => (int?)item.WorkflowVersionNumber)
                            .SingleOrDefault();
                    snapshots.Add(new CaptureDocumentTypeSnapshot(
                        eligibleType.DocumentTypeId, eligibleType.RowVersion, eligibleType.TypeCode,
                        eligibleType.Name, selectedWorkflowVersion is null ? null : selectedWorkflowId,
                        selectedWorkflowVersion));
                }
                var settings = new Dictionary<string, string>(sessionProfile.ScannerSettings,
                    StringComparer.OrdinalIgnoreCase)
                {
                    [CaptureSessionSettings.DocumentTypeSnapshots] =
                        System.Text.Json.JsonSerializer.Serialize(snapshots)
                };
                sessionProfile = sessionProfile with { ScannerSettings = settings };
            }

            var sessionId = Guid.NewGuid();
            var token = CaptureSecurity.CreateAgentToken();
            var expiresAt = DateTimeOffset.UtcNow.AddMinutes(30);
            var session = await capture.CreateSessionAsync(new CreateCaptureSessionCommand(
                sessionId, tenant.Current.TenantId, sessionProfile, documentType.RowVersion, workflowVersion,
                user.UserId, CaptureSecurity.HashAgentToken(token), request.ExpectedPageCount, expiresAt), ct);
            if (manifestItem is not null && !await manifests.LinkManifestItemAsync(tenant.Current.TenantId,
                manifestItem.ManifestBatchId, manifestItem.ExternalDocumentId, sessionId, ct))
            {
                await capture.FailAgentSessionAsync(tenant.Current.TenantId, sessionId,
                    "ManifestItemLinkConflict", "The manifest item was linked by another request.", ct);
                return Results.Conflict(new { error = "ManifestItemUnavailable" });
            }
            if (isQuickScan)
                await capture.DeleteProfileAsync(tenant.Current.TenantId, profile.ProfileId, profile.RowVersion, ct);
            await audit.AppendAsync(new AuditEvent(Guid.NewGuid(), tenant.Current.TenantId, user.UserId,
                AuditAction.CaptureSessionCreated, "CaptureSession", sessionId.ToString(), true, null,
                new Dictionary<string, string>
                {
                    ["profileId"] = isQuickScan ? string.Empty : profile.ProfileId.ToString(),
                    ["configurationMode"] = isQuickScan ? "QuickScan" : "SavedProfile",
                    ["roomId"] = profile.RoomId.ToString(),
                    ["groupingMode"] = request.GroupingMode ?? string.Empty,
                    ["folderMetadataFieldCount"] = CaptureFolderImportSettings.MetadataMappings(profile.ScannerSettings).Count.ToString(),
                    ["sourceMetadataFieldCount"] = (request.SourceMetadata?.Count ?? 0).ToString(),
                    ["hasSourceBatchId"] = (!string.IsNullOrWhiteSpace(request.SourceBatchId)).ToString(),
                    ["hasExternalDocumentId"] = (!string.IsNullOrWhiteSpace(request.ExternalDocumentId)).ToString(),
                    ["interactiveReview"] = request.InteractiveReview.ToString(),
                    ["expiresAt"] = expiresAt.ToString("O")
                }, DateTimeOffset.UtcNow), ct);
            if (manifestItem is not null)
                await audit.AppendAsync(new AuditEvent(Guid.NewGuid(), tenant.Current.TenantId, user.UserId,
                    AuditAction.CaptureManifestItemLinked, "CaptureManifestItem", manifestItem.ManifestItemId.ToString(),
                    true, null, new Dictionary<string, string>
                    {
                        ["manifestBatchId"] = manifestItem.ManifestBatchId.ToString(),
                        ["sessionId"] = sessionId.ToString()
                    }, DateTimeOffset.UtcNow), ct);
            return Results.Created($"/api/capture/sessions/{sessionId}", new
            {
                session,
                agentToken = token,
                launchUri = $"contentverse-capture://start/{sessionId:N}?token={Uri.EscapeDataString(token)}"
            });
        });

        captureApi.MapGet("/sessions/resumable", async (
            int? limit, ITenantContextAccessor tenant, IIdentityResolver identity, ICaptureRepository capture,
            CancellationToken ct) =>
        {
            var user = await ResolveCaptureManagerAsync(tenant, identity, ct);
            return user is null
                ? Results.Forbid()
                : Results.Ok(await capture.ListResumableSessionsAsync(
                    tenant.Current.TenantId, user.UserId, limit ?? 20, ct));
        });

        captureApi.MapPost("/sessions/{sessionId:guid}/resume", async (
            Guid sessionId, ITenantContextAccessor tenant, IIdentityResolver identity,
            ICaptureRepository capture, ISaasAdministrationRepository saasAccess,
            DeploymentProfile deployment, CancellationToken ct) =>
        {
            var user = await ResolveCaptureManagerAsync(tenant, identity, ct);
            if (user is null) return Results.Forbid();
            var existing = await capture.FindSessionAsync(tenant.Current.TenantId, sessionId, ct);
            if (existing is null) return Results.NotFound();
            if (!await DocumentEndpoints.CanAccessRoomAsync(tenant, user, existing.RoomId, saasAccess, deployment, ct))
                return Results.Json(new { error = "RoomAccessDenied" }, statusCode: StatusCodes.Status403Forbidden);
            var token = CaptureSecurity.CreateAgentToken();
            var session = await capture.RotateAgentTokenAsync(tenant.Current.TenantId, sessionId,
                CaptureSecurity.HashAgentToken(token), DateTimeOffset.UtcNow.AddMinutes(30), ct);
            return session is null
                ? Results.Conflict(new { error = "CaptureSessionNotOpen" })
                : Results.Ok(new
                {
                    session,
                    agentToken = token,
                    launchUri = $"contentverse-capture://start/{sessionId:N}?token={Uri.EscapeDataString(token)}"
                });
        });

        captureApi.MapGet("/sessions/{sessionId:guid}", async (
            Guid sessionId, ITenantContextAccessor tenant, IIdentityResolver identity, ICaptureRepository capture,
            CancellationToken ct) =>
        {
            var user = await ResolveCaptureManagerAsync(tenant, identity, ct);
            if (user is null) return Results.Forbid();
            var session = await capture.FindSessionAsync(tenant.Current.TenantId, sessionId, ct);
            return session is null ? Results.NotFound() : Results.Ok(session);
        });
        captureApi.MapPost("/sessions/{sessionId:guid}/ai/preflight", async (
            Guid sessionId, CaptureAiPreflightRequest request,
            ITenantContextAccessor tenant, IIdentityResolver identity, ICaptureRepository capture,
            ISaasAdministrationRepository saasAccess, DeploymentProfile deployment,
            IConfiguration configuration, CancellationToken ct) =>
        {
            var user = await ResolveCaptureManagerAsync(tenant, identity, ct);
            if (user is null) return Results.Forbid();
            var session = await capture.FindSessionAsync(tenant.Current.TenantId, sessionId, ct);
            if (session is null) return Results.NotFound();
            if (!await DocumentEndpoints.CanAccessRoomAsync(tenant, user, session.RoomId, saasAccess, deployment, ct))
                return Results.Json(new { error = "RoomAccessDenied" }, statusCode: StatusCodes.Status403Forbidden);
            try
            {
                var effectiveSettings = EffectiveAiSettings(session.ScannerSettings, configuration);
                var policy = CaptureSessionSettings.AiPolicy(effectiveSettings);
                var allPages = await capture.ListPagesAsync(session.TenantId, sessionId, ct);
                var candidates = await capture.ListCandidatesAsync(session.TenantId, sessionId, ct);
                var candidate = request.CandidateOrdinal is int candidateOrdinal
                    ? candidates.SingleOrDefault(item => item.Ordinal == candidateOrdinal)
                    : candidates.Count == 1 ? candidates[0] : null;
                if (request.CandidateOrdinal is not null && candidate is null)
                    throw new ArgumentException("The selected document candidate is unavailable.");
                var scopedPages = candidate is null ? allPages : allPages.Where(page => candidate.PageOrdinals.Contains(page.Ordinal)).ToArray();
                var decision = CaptureSessionSettings.EvaluateAiWorkload(
                    effectiveSettings,
                    scopedPages.Count,
                    SelectedPagePositions(scopedPages, request.SelectedPageOrdinals),
                    automaticProcessingAllowed: false);
                return Results.Ok(new { policy, decision });
            }
            catch (ArgumentException exception)
            {
                return Results.BadRequest(new { error = "CaptureAiWorkloadInvalid", message = exception.Message });
            }
        });
        captureApi.MapPost("/sessions/{sessionId:guid}/ai/jobs", async (
            Guid sessionId, StartCaptureAiJobRequest request,
            ITenantContextAccessor tenant, IIdentityResolver identity, ICaptureRepository capture,
            ISaasAdministrationRepository saasAccess, DeploymentProfile deployment,
            IDocumentJobQueue jobs, IAuditTrail audit, IConfiguration configuration, CancellationToken ct) =>
        {
            var user = await ResolveCaptureManagerAsync(tenant, identity, ct);
            if (user is null) return Results.Forbid();
            var session = await capture.FindSessionAsync(tenant.Current.TenantId, sessionId, ct);
            if (session is null) return Results.NotFound();
            if (!await DocumentEndpoints.CanAccessRoomAsync(tenant, user, session.RoomId, saasAccess, deployment, ct))
                return Results.Json(new { error = "RoomAccessDenied" }, statusCode: StatusCodes.Status403Forbidden);

            try
            {
                var effectiveSettings = EffectiveAiSettings(session.ScannerSettings, configuration);
                var policy = CaptureSessionSettings.AiPolicy(effectiveSettings);
                if (!CaptureAiCapabilityAllowed(policy, request.Capability))
                    return Results.BadRequest(new { error = "CaptureAiCapabilityDisabled", message = "The requested AI capability is disabled in this capture profile." });
                if (request.Capability is not CaptureAiCapability.QuestionAnswer &&
                    session.Status != CaptureSessionStatus.NeedsReview)
                    return Results.BadRequest(new { error = "CaptureAiReviewSessionRequired", message = "Classification and extraction suggestions can be requested only while the capture session needs review." });
                var candidates = await capture.ListCandidatesAsync(session.TenantId, sessionId, ct);
                var candidate = candidates.SingleOrDefault(item => item.Ordinal == request.CandidateOrdinal);
                if (candidate is null)
                    return Results.BadRequest(new { error = "CaptureCandidateUnavailable" });
                var pages = (await capture.ListPagesAsync(session.TenantId, sessionId, ct))
                    .Where(page => candidate.PageOrdinals.Contains(page.Ordinal)).OrderBy(page => page.Ordinal).ToArray();
                if (request.SelectedPageOrdinals?.Any(ordinal => !candidate.PageOrdinals.Contains(ordinal)) == true)
                    return Results.BadRequest(new { error = "CaptureAiPageOutsideCandidate" });
                var decision = CaptureSessionSettings.EvaluateAiWorkload(
                    effectiveSettings, pages.Length, SelectedPagePositions(pages, request.SelectedPageOrdinals),
                    automaticProcessingAllowed: false);
                if (!decision.Allowed)
                    return Results.BadRequest(new { error = decision.ReasonCode, decision });
                if (request.Capability == CaptureAiCapability.QuestionAnswer && string.IsNullOrWhiteSpace(request.Question))
                    return Results.BadRequest(new { error = "CaptureAiQuestionRequired", message = "A question is required for document Q&A." });
                if (request.Question?.Length > 2000)
                    return Results.BadRequest(new { error = "CaptureAiQuestionTooLong", message = "The question cannot exceed 2,000 characters." });

                var ordinals = SelectAiSourcePageOrdinals(policy, pages, request.SelectedPageOrdinals);
                var jobId = Guid.NewGuid();
                var metadata = new Dictionary<string, string>
                {
                    [CaptureAiJobMetadata.SessionId] = sessionId.ToString("D"),
                    [CaptureAiJobMetadata.CandidateOrdinal] = candidate.Ordinal.ToString(),
                    [CaptureAiJobMetadata.Capability] = request.Capability.ToString(),
                    [CaptureAiJobMetadata.PageOrdinals] = string.Join(',', ordinals)
                };
                if (!string.IsNullOrWhiteSpace(request.Question))
                    metadata[CaptureAiJobMetadata.Question] = request.Question.Trim();
                var job = new DocumentProcessingJob(
                    jobId, session.TenantId, user.UserId, DocumentJobType.CaptureAiInference,
                    pages.First(page => ordinals.Contains(page.Ordinal)).ObjectKey, null,
                    metadata, DateTimeOffset.UtcNow, Priority: 120);
                await jobs.EnqueueAsync(job, ct);
                await audit.AppendAsync(new AuditEvent(Guid.NewGuid(), session.TenantId, user.UserId,
                    "capture.ai_job_queued", "CaptureAiJob", jobId.ToString(), true, null,
                    new Dictionary<string, string>
                    {
                        ["sessionId"] = sessionId.ToString(),
                        ["aiOperation"] = request.Capability.ToString(),
                        ["pageCount"] = decision.RequestedPageCount.ToString()
                    }, DateTimeOffset.UtcNow), ct);
                return Results.Accepted($"/api/capture/ai/jobs/{jobId}", new
                {
                    jobId,
                    status = "Queued",
                    capability = request.Capability,
                    pageOrdinals = ordinals
                });
            }
            catch (ArgumentException exception)
            {
                return Results.BadRequest(new { error = "CaptureAiWorkloadInvalid", message = exception.Message });
            }
        });
        captureApi.MapGet("/sessions/{sessionId:guid}/ai/latest-job", async (
            Guid sessionId, int candidateOrdinal, ITenantContextAccessor tenant, IIdentityResolver identity,
            ICaptureAiJobRepository aiJobs, ICaptureRepository capture,
            ISaasAdministrationRepository saasAccess, DeploymentProfile deployment, CancellationToken ct) =>
        {
            var user = await ResolveCaptureManagerAsync(tenant, identity, ct);
            if (user is null) return Results.Forbid();
            if (candidateOrdinal < 1) return Results.BadRequest();
            var session = await capture.FindSessionAsync(tenant.Current.TenantId, sessionId, ct);
            if (session is null) return Results.NotFound();
            if (!await DocumentEndpoints.CanAccessRoomAsync(tenant, user, session.RoomId, saasAccess, deployment, ct))
                return Results.Json(new { error = "RoomAccessDenied" }, statusCode: StatusCodes.Status403Forbidden);
            var jobId = await aiJobs.FindLatestJobIdAsync(tenant.Current.TenantId, sessionId, candidateOrdinal, ct);
            return Results.Ok(new { jobId });
        });
        captureApi.MapGet("/ai/jobs/{jobId:guid}", async (
            Guid jobId, ITenantContextAccessor tenant, IIdentityResolver identity,
            ICaptureAiJobRepository aiJobs, ICaptureRepository capture,
            ISaasAdministrationRepository saasAccess, DeploymentProfile deployment, IDocumentTypeRepository documentTypes, CancellationToken ct) =>
        {
            var user = await ResolveCaptureManagerAsync(tenant, identity, ct);
            if (user is null) return Results.Forbid();
            var job = await aiJobs.FindAsync(tenant.Current.TenantId, jobId, ct);
            if (job is null) return Results.NotFound();
            var session = await capture.FindSessionAsync(job.TenantId, job.SessionId, ct);
            if (session is null) return Results.NotFound();
            if (!await DocumentEndpoints.CanAccessRoomAsync(tenant, user, session.RoomId, saasAccess, deployment, ct))
                return Results.Json(new { error = "RoomAccessDenied" }, statusCode: StatusCodes.Status403Forbidden);
            if (job.Capability == CaptureAiCapability.ExtractMetadata && job.ResultJson is not null)
            {
                var candidate = (await capture.ListCandidatesAsync(job.TenantId, job.SessionId, ct))
                    .SingleOrDefault(item => item.Ordinal == job.CandidateOrdinal);
                var type = await documentTypes.FindAsync(job.TenantId, candidate?.DocumentTypeId ?? session.DocumentTypeId, ct);
                if (type is not null)
                {
                    try { job = job with { ResultJson = CaptureAiDateNormalization.NormalizeJson(type, job.ResultJson) }; }
                    catch (Exception exception) when (exception is InvalidDataException or System.Text.Json.JsonException)
                    { return Results.BadRequest(new { error = "CaptureAiSuggestionInvalid", message = "The saved AI suggestion cannot be interpreted." }); }
                }
            }
            return Results.Ok(job);
        });
        captureApi.MapDelete("/ai/jobs/{jobId:guid}", async (
            Guid jobId, ITenantContextAccessor tenant, IIdentityResolver identity,
            ICaptureAiJobRepository aiJobs, ICaptureRepository capture,
            ISaasAdministrationRepository saasAccess, DeploymentProfile deployment,
            IAuditTrail audit, CancellationToken ct) =>
        {
            var user = await ResolveCaptureManagerAsync(tenant, identity, ct);
            if (user is null) return Results.Forbid();
            var job = await aiJobs.FindAsync(tenant.Current.TenantId, jobId, ct);
            if (job is null) return Results.NotFound();
            var session = await capture.FindSessionAsync(job.TenantId, job.SessionId, ct);
            if (session is null) return Results.NotFound();
            if (!await DocumentEndpoints.CanAccessRoomAsync(tenant, user, session.RoomId, saasAccess, deployment, ct))
                return Results.Json(new { error = "RoomAccessDenied" }, statusCode: StatusCodes.Status403Forbidden);
            if (!await aiJobs.CancelQueuedAsync(job.TenantId, jobId, ct))
                return Results.Conflict(new { error = "CaptureAiJobNotQueued", message = "Only a queued AI job can be cancelled." });
            await audit.AppendAsync(new AuditEvent(Guid.NewGuid(), job.TenantId, user.UserId,
                "capture.ai_job_cancelled", "CaptureAiJob", jobId.ToString(), true, null,
                new Dictionary<string, string> { ["sessionId"] = job.SessionId.ToString() }, DateTimeOffset.UtcNow), ct);
            return Results.NoContent();
        });
        captureApi.MapPost("/ai/jobs/{jobId:guid}/review", async (
            Guid jobId, ReviewCaptureAiJobRequest request,
            ITenantContextAccessor tenant, IIdentityResolver identity,
            ICaptureAiJobRepository aiJobs, ICaptureRepository capture,
            IDocumentTypeRepository documentTypes, ISaasAdministrationRepository saasAccess,
            DeploymentProfile deployment, IAuditTrail audit, CancellationToken ct) =>
        {
            var user = await ResolveCaptureManagerAsync(tenant, identity, ct);
            if (user is null) return Results.Forbid();
            var job = await aiJobs.FindAsync(tenant.Current.TenantId, jobId, ct);
            if (job is null) return Results.NotFound();
            var session = await capture.FindSessionAsync(job.TenantId, job.SessionId, ct);
            if (session is null) return Results.NotFound();
            if (!await DocumentEndpoints.CanAccessRoomAsync(tenant, user, session.RoomId, saasAccess, deployment, ct))
                return Results.Json(new { error = "RoomAccessDenied" }, statusCode: StatusCodes.Status403Forbidden);
            if (job.Status != "Succeeded" || string.IsNullOrWhiteSpace(job.ResultJson))
                return Results.Conflict(new { error = "CaptureAiResultUnavailable" });
            if (job.ReviewStatus != "Pending")
                return Results.Conflict(new { error = "CaptureAiResultAlreadyReviewed" });

            var candidate = (await capture.ListCandidatesAsync(job.TenantId, job.SessionId, ct))
                .SingleOrDefault(item => item.Ordinal == job.CandidateOrdinal);
            if (candidate is null) return Results.BadRequest(new { error = "CaptureCandidateUnavailable" });
            var now = DateTimeOffset.UtcNow;
            var reviewStatus = "Rejected";
            var acceptedKeys = Array.Empty<string>();
            try
            {
                if (request.Decision == CaptureAiReviewDecision.Accept)
                {
                    if (job.Capability is not CaptureAiCapability.QuestionAnswer &&
                        session.Status != CaptureSessionStatus.NeedsReview)
                        return Results.Conflict(new { error = "CaptureAiReviewSessionClosed" });
                    var frozenTypes = await LoadFrozenCaptureDocumentTypesAsync(session, documentTypes, ct);
                    if (job.Capability == CaptureAiCapability.ClassifyDocument)
                    {
                        var suggestion = CaptureAiResultParser.ParseClassification(job.ResultJson);
                        if (suggestion.DocumentTypeId is not Guid documentTypeId ||
                            !frozenTypes.TryGetValue(documentTypeId, out var selectedType))
                            return Results.BadRequest(new { error = "CaptureAiSuggestedDocumentTypeInvalid" });
                        await capture.RecordCandidateClassificationAsync(job.TenantId, job.SessionId,
                            candidate.Ordinal, selectedType.DocumentTypeId, selectedType.RowVersion,
                            suggestion.Confidence, System.Text.Json.JsonSerializer.Serialize(new
                            {
                                source = "AIReviewerAccepted",
                                aiJobId = job.JobId,
                                reviewerUserId = user.UserId,
                                suggestion.Reasoning,
                                reviewedAt = now
                            }), ct);
                        reviewStatus = "Accepted";
                    }
                    else if (job.Capability == CaptureAiCapability.ExtractMetadata)
                    {
                        var selectedTypeId = candidate.DocumentTypeId ?? session.DocumentTypeId;
                        if (!frozenTypes.TryGetValue(selectedTypeId, out var selectedType))
                            return Results.BadRequest(new { error = "CaptureCandidateDocumentTypeInvalid" });
                        var suggestion = CaptureAiDateNormalization.Normalize(selectedType, job.ResultJson);
                        acceptedKeys = (request.AcceptedFieldKeys ?? []).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                        if (acceptedKeys.Length == 0)
                            return Results.BadRequest(new { error = "CaptureAiAcceptedFieldsRequired" });
                        if (acceptedKeys.Any(key => !suggestion.Values.ContainsKey(key)))
                            return Results.BadRequest(new { error = "CaptureAiAcceptedFieldInvalid" });
                        if (acceptedKeys.Intersect(suggestion.UnresolvedFields ?? [], StringComparer.OrdinalIgnoreCase).Any())
                            return Results.BadRequest(new { error = "CaptureAiDateConfirmationRequired", message = "Confirm unresolved dates in the document fields before saving." });
                        var accepted = acceptedKeys.ToDictionary(key => key, key => suggestion.Values[key],
                            StringComparer.OrdinalIgnoreCase);
                        var validated = DocumentMetadataValueValidator.Validate(selectedType,
                            accepted.Select(item => new DocumentMetadataInput(item.Key, item.Value)).ToArray(),
                            requireRequiredFields: false);
                        var canonical = validated.ToDictionary(item => item.FieldKey, item => item.ValueJson,
                            StringComparer.OrdinalIgnoreCase);
                        await capture.SaveCandidateMetadataOverridesAsync(job.TenantId, job.SessionId,
                            candidate.Ordinal, canonical, ct);
                        reviewStatus = acceptedKeys.Length == suggestion.Values.Count ? "Accepted" : "PartiallyAccepted";
                    }
                    else reviewStatus = "Accepted";
                }

                var reviewJson = System.Text.Json.JsonSerializer.Serialize(new
                {
                    decision = request.Decision.ToString(),
                    acceptedFieldKeys = acceptedKeys
                });
                if (!await aiJobs.ReviewAsync(new ReviewCaptureAiResultCommand(
                        job.JobId, job.TenantId, reviewStatus, user.UserId, reviewJson, now), ct))
                    return Results.Conflict(new { error = "CaptureAiResultAlreadyReviewed" });
                await audit.AppendAsync(new AuditEvent(Guid.NewGuid(), job.TenantId, user.UserId,
                    "capture.ai_result_reviewed", "CaptureAiJob", job.JobId.ToString(), true, null,
                    new Dictionary<string, string>
                    {
                        ["sessionId"] = job.SessionId.ToString(),
                        ["candidateOrdinal"] = job.CandidateOrdinal.ToString(),
                        ["aiOperation"] = job.Capability.ToString(),
                        ["reviewStatus"] = reviewStatus,
                        ["acceptedFieldCount"] = acceptedKeys.Length.ToString()
                    }, now), ct);
                var reviewedJob = await aiJobs.FindAsync(job.TenantId, job.JobId, ct);
                if (reviewedJob is { Capability: CaptureAiCapability.ExtractMetadata, ResultJson: not null } &&
                    request.Decision == CaptureAiReviewDecision.Accept)
                {
                    var responseType = await documentTypes.FindAsync(job.TenantId,
                        candidate.DocumentTypeId ?? session.DocumentTypeId, ct);
                    if (responseType is not null)
                        reviewedJob = reviewedJob with { ResultJson = CaptureAiDateNormalization.NormalizeJson(responseType, reviewedJob.ResultJson) };
                }
                return Results.Ok(reviewedJob);
            }
            catch (Exception exception) when (exception is InvalidDataException or DocumentMetadataValidationException or CaptureStateException)
            {
                return Results.BadRequest(new { error = "CaptureAiSuggestionInvalid", message = exception.Message });
            }
        });
        captureApi.MapGet("/ai/provider/health", async (
            ITenantContextAccessor tenant, IIdentityResolver identity, IConfiguration configuration,
            IHttpClientFactory clients, ICaptureAiProviderRepository providerSettings, ICaptureAiSecretProtector secrets, CancellationToken ct) =>
        {
            var user = await ResolveCaptureManagerAsync(tenant, identity, ct);
            if (user is null) return Results.Forbid();
            var enabled = configuration.GetValue<bool>("CaptureAI:Enabled");
            var endpoint = configuration["CaptureAI:Endpoint"] ?? "http://127.0.0.1:8000";
            var modelId = configuration["CaptureAI:ModelId"] ?? "Qwen/Qwen3-VL-8B-Instruct";
            var savedProvider = await providerSettings.ReadAsync(ct);
            var gemini = savedProvider?.Provider == "Gemini";
            var apiKey = configuration["CaptureAI:ApiKey"];
            if (savedProvider is not null)
            {
                enabled = savedProvider.Enabled;
                endpoint = savedProvider.Endpoint();
                modelId = savedProvider.ModelId();
                var protectedKey = savedProvider.ProtectedKey();
                apiKey = protectedKey is null ? null : secrets.Unprotect(protectedKey);
            }
            if (!enabled) return Results.Ok(new { enabled, reachable = false, modelId, status = "Disabled" });
            if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var baseUri) || baseUri.Scheme is not ("http" or "https"))
                return Results.Ok(new { enabled, reachable = false, modelId, status = "InvalidConfiguration" });
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, gemini ? new Uri(CaptureAiProviderProtocol.GeminiEndpoint + "models/" + Uri.EscapeDataString(modelId)) : new Uri(new Uri(endpoint.TrimEnd('/') + "/"), "v1/models"));
                if (!string.IsNullOrWhiteSpace(apiKey))
                {
                    if (gemini) request.Headers.Add("x-goog-api-key", apiKey);
                    else request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", apiKey);
                }
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromSeconds(10));
                using var response = await clients.CreateClient("CaptureAiHealth")
                    .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
                if (!response.IsSuccessStatusCode)
                    return Results.Ok(new { enabled, reachable = false, modelId, status = $"Http{(int)response.StatusCode}" });
                var payload = await ExternalHttpContentReader.ReadAsStringAsync(response.Content,
                    ExternalHttpContentReader.ReferenceBodyLimitBytes, timeout.Token);
                if (payload is null)
                    return Results.Ok(new { enabled, reachable = false, modelId, status = "ResponseTooLarge" });
                using var models = System.Text.Json.JsonDocument.Parse(payload);
                var modelAvailable = gemini ? models.RootElement.TryGetProperty("supportedGenerationMethods", out var methods) && methods.EnumerateArray().Any(method => method.GetString() == "generateContent") : models.RootElement.TryGetProperty("data", out var data) &&
                    data.ValueKind == System.Text.Json.JsonValueKind.Array &&
                    data.EnumerateArray().Any(value => value.TryGetProperty("id", out var id) && id.GetString() == modelId);
                return Results.Ok(new { enabled, reachable = true, modelId,
                    status = modelAvailable ? "Ready" : "ModelUnavailable" });
            }
            catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
            {
                return Results.Ok(new { enabled, reachable = false, modelId, status = "Unavailable" });
            }
        });
        captureApi.MapPost("/sessions/{sessionId:guid}/hold", async (
            Guid sessionId, CompleteInteractiveCaptureSessionRequest request,
            ITenantContextAccessor tenant, IIdentityResolver identity,
            ICaptureRepository capture, ISaasAdministrationRepository saasAccess,
            DeploymentProfile deployment, IAuditTrail audit, CancellationToken ct) =>
        {
            var user = await ResolveCaptureManagerAsync(tenant, identity, ct);
            if (user is null) return Results.Forbid();
            var existing = await capture.FindSessionAsync(tenant.Current.TenantId, sessionId, ct);
            if (existing is null) return Results.NotFound();
            if (!await DocumentEndpoints.CanAccessRoomAsync(tenant, user, existing.RoomId, saasAccess, deployment, ct))
                return Results.Json(new { error = "RoomAccessDenied" }, statusCode: StatusCodes.Status403Forbidden);
            string? pagePlanJson = null;
            if (request.Pages is not null)
            {
                var available = await capture.ListPagesAsync(existing.TenantId, sessionId, ct);
                var plan = request.Pages.ToArray();
                if (plan.Length == 0 || plan.Length > 10000 ||
                    plan.Select(item => item.PageId).Distinct().Count() != plan.Length)
                    return Results.BadRequest(new { error = "CapturePagePlanInvalid" });
                var manualGroups = plan.Any(item => item.DocumentGroup is not null);
                if (manualGroups && (plan.Any(item => item.DocumentGroup is null) ||
                    !ValidManualDocumentGroups(plan.Select(item => item.DocumentGroup!.Value))))
                    return Results.BadRequest(new { error = "CaptureDocumentGroupsInvalid" });
                var availableById = available.ToDictionary(page => page.PageId);
                foreach (var item in plan)
                    if (!availableById.TryGetValue(item.PageId, out var page) ||
                        item.RotationDegrees is not (0 or 90 or 180 or 270) ||
                        item.RotationDegrees != 0 && page.MediaType is not ("image/jpeg" or "image/png" or "image/tiff"))
                        return Results.BadRequest(new { error = "CapturePagePlanInvalid" });
                pagePlanJson = System.Text.Json.JsonSerializer.Serialize(plan);
            }
            var retainUntil = DateTimeOffset.UtcNow.AddDays(inboxRetentionDays);
            var held = await capture.HoldSessionForIndexingAsync(existing.TenantId, sessionId, retainUntil, pagePlanJson, ct);
            if (held is null) return Results.Conflict(new { error = "CaptureSessionNotOpen" });
            await audit.AppendAsync(new AuditEvent(Guid.NewGuid(), held.TenantId, user.UserId,
                AuditAction.CaptureInboxHeld, "CaptureSession", held.SessionId.ToString(), true, null,
                new Dictionary<string, string>
                {
                    ["pageCount"] = held.PageCount.ToString(),
                    ["retainUntil"] = held.ExpiresAt.ToString("O"),
                    ["sourceKind"] = held.SourceKind.ToString()
                }, DateTimeOffset.UtcNow), ct);
            return Results.Ok(held);
        });
        captureApi.MapDelete("/sessions/{sessionId:guid}", async (
            Guid sessionId, ITenantContextAccessor tenant, IIdentityResolver identity,
            ICaptureRepository capture, ISaasAdministrationRepository saasAccess,
            DeploymentProfile deployment, IAuditTrail audit, CancellationToken ct) =>
        {
            var user = await ResolveCaptureManagerAsync(tenant, identity, ct);
            if (user is null) return Results.Forbid();
            var existing = await capture.FindSessionAsync(tenant.Current.TenantId, sessionId, ct);
            if (existing is null) return Results.NotFound();
            if (!await DocumentEndpoints.CanAccessRoomAsync(tenant, user, existing.RoomId, saasAccess, deployment, ct))
                return Results.Json(new { error = "RoomAccessDenied" }, statusCode: StatusCodes.Status403Forbidden);
            if (!await capture.FailAgentSessionAsync(existing.TenantId, sessionId,
                    "CaptureWorkstationDiscarded", "The active scan workstation was closed without submitting its pages.", ct))
                return Results.Conflict(new { error = "CaptureSessionNotOpen" });
            await audit.AppendAsync(new AuditEvent(Guid.NewGuid(), existing.TenantId, user.UserId,
                AuditAction.CaptureWorkstationDiscarded, "CaptureSession", sessionId.ToString(), true, null,
                new Dictionary<string, string>
                {
                    ["pageCount"] = existing.PageCount.ToString(),
                    ["sourceKind"] = existing.SourceKind.ToString()
                }, DateTimeOffset.UtcNow), ct);
            return Results.NoContent();
        });
        captureApi.MapDelete("/sessions/{sessionId:guid}/inbox", async (
            Guid sessionId, ITenantContextAccessor tenant, IIdentityResolver identity,
            ICaptureRepository capture, ISaasAdministrationRepository saasAccess,
            DeploymentProfile deployment, IAuditTrail audit, CancellationToken ct) =>
        {
            var user = await ResolveCaptureManagerAsync(tenant, identity, ct);
            if (user is null) return Results.Forbid();
            var existing = await capture.FindSessionAsync(tenant.Current.TenantId, sessionId, ct);
            if (existing is null) return Results.NotFound();
            if (!await DocumentEndpoints.CanAccessRoomAsync(tenant, user, existing.RoomId, saasAccess, deployment, ct))
                return Results.Json(new { error = "RoomAccessDenied" }, statusCode: StatusCodes.Status403Forbidden);
            if (!await capture.FailAgentSessionAsync(existing.TenantId, sessionId,
                    "CaptureInboxDiscarded", "The staged capture was discarded by an authorized user.", ct))
                return Results.Conflict(new { error = "CaptureSessionNotOpen" });
            await audit.AppendAsync(new AuditEvent(Guid.NewGuid(), existing.TenantId, user.UserId,
                AuditAction.CaptureInboxDiscarded, "CaptureSession", sessionId.ToString(), true, null,
                new Dictionary<string, string> { ["pageCount"] = existing.PageCount.ToString() },
                DateTimeOffset.UtcNow), ct);
            return Results.NoContent();
        });
        captureApi.MapGet("/sessions/{sessionId:guid}/candidates", async (
            Guid sessionId, ITenantContextAccessor tenant, IIdentityResolver identity, ICaptureRepository capture,
            CancellationToken ct) =>
        {
            var user = await ResolveCaptureManagerAsync(tenant, identity, ct);
            if (user is null) return Results.Forbid();
            if (await capture.FindSessionAsync(tenant.Current.TenantId, sessionId, ct) is null)
                return Results.NotFound();
            return Results.Ok(await capture.ListCandidatesAsync(tenant.Current.TenantId, sessionId, ct));
        });
        captureApi.MapGet("/sessions/{sessionId:guid}/pages", async (
            Guid sessionId, ITenantContextAccessor tenant, IIdentityResolver identity, ICaptureRepository capture,
            ISaasAdministrationRepository saasAccess, DeploymentProfile deployment, CancellationToken ct) =>
        {
            var user = await ResolveCaptureManagerAsync(tenant, identity, ct);
            if (user is null) return Results.Forbid();
            var session = await capture.FindSessionAsync(tenant.Current.TenantId, sessionId, ct);
            if (session is null) return Results.NotFound();
            if (!await DocumentEndpoints.CanAccessRoomAsync(tenant, user, session.RoomId, saasAccess, deployment, ct))
                return Results.Json(new { error = "RoomAccessDenied" }, statusCode: StatusCodes.Status403Forbidden);
            var pages = await capture.ListPagesAsync(tenant.Current.TenantId, sessionId, ct);
            return Results.Ok(pages.Select(page => new
            {
                page.PageId,
                page.Ordinal,
                page.FileName,
                page.MediaType,
                sizeBytes = page.PlaintextSizeBytes,
                page.PlaintextSha256,
                page.CapturedAt
            }));
        });
        captureApi.MapGet("/sessions/{sessionId:guid}/pages/{pageId:guid}/thumbnail", async (
            Guid sessionId, Guid pageId, HttpContext http, ITenantContextAccessor tenant,
            IIdentityResolver identity, ICaptureRepository capture, IEncryptedObjectStore objectStore,
            IContentThumbnailService thumbnails, ISaasAdministrationRepository saasAccess,
            DeploymentProfile deployment, CancellationToken ct) =>
        {
            var user = await ResolveCaptureManagerAsync(tenant, identity, ct);
            if (user is null) return Results.Forbid();
            var session = await capture.FindSessionAsync(tenant.Current.TenantId, sessionId, ct);
            if (session is null) return Results.NotFound();
            if (!await DocumentEndpoints.CanAccessRoomAsync(tenant, user, session.RoomId, saasAccess, deployment, ct))
                return Results.Json(new { error = "RoomAccessDenied" }, statusCode: StatusCodes.Status403Forbidden);
            var page = (await capture.ListPagesAsync(tenant.Current.TenantId, sessionId, ct))
                .SingleOrDefault(item => item.PageId == pageId);
            if (page is null) return Results.NotFound();
            await using var source = new MemoryStream();
            await objectStore.CopyToAsync(session.TenantId, PageLocator(page), source, ct);
            source.Position = 0;
            var thumbnail = await thumbnails.RenderWorkstationThumbnailAsync(source, page.FileName, page.MediaType,
                $"capture-{page.PageId:N}-{page.PlaintextSha256}", ct);
            http.Response.Headers.ETag = thumbnail.EntityTag;
            http.Response.Headers.CacheControl = "private, max-age=1800";
            return Results.Bytes(thumbnail.Bytes, thumbnail.ContentType);
        });
        captureApi.MapGet("/sessions/{sessionId:guid}/pages/{pageId:guid}/preview", async (
            Guid sessionId, Guid pageId, HttpContext http, ITenantContextAccessor tenant,
            IIdentityResolver identity, ICaptureRepository capture, IEncryptedObjectStore objectStore,
            IContentThumbnailService thumbnails, ISaasAdministrationRepository saasAccess,
            DeploymentProfile deployment, CancellationToken ct) =>
        {
            var user = await ResolveCaptureManagerAsync(tenant, identity, ct);
            if (user is null) return Results.Forbid();
            var session = await capture.FindSessionAsync(tenant.Current.TenantId, sessionId, ct);
            if (session is null) return Results.NotFound();
            if (!await DocumentEndpoints.CanAccessRoomAsync(tenant, user, session.RoomId, saasAccess, deployment, ct))
                return Results.Json(new { error = "RoomAccessDenied" }, statusCode: StatusCodes.Status403Forbidden);
            var page = (await capture.ListPagesAsync(tenant.Current.TenantId, sessionId, ct))
                .SingleOrDefault(item => item.PageId == pageId);
            if (page is null) return Results.NotFound();
            await using var source = new MemoryStream();
            await objectStore.CopyToAsync(session.TenantId, PageLocator(page), source, ct);
            source.Position = 0;
            var preview = await thumbnails.RenderPreviewAsync(source, page.FileName, page.MediaType,
                $"capture-{page.PageId:N}-{page.PlaintextSha256}", ct);
            http.Response.Headers.ETag = preview.EntityTag;
            http.Response.Headers.CacheControl = "private, max-age=1800";
            return Results.Bytes(preview.Bytes, preview.ContentType);
        });
        captureApi.MapGet("/sessions/{sessionId:guid}/pages/{pageId:guid}/content", async (
            Guid sessionId, Guid pageId, ITenantContextAccessor tenant, IIdentityResolver identity,
            ICaptureRepository capture, IEncryptedObjectStore objectStore,
            ISaasAdministrationRepository saasAccess, DeploymentProfile deployment, CancellationToken ct) =>
        {
            var user = await ResolveCaptureManagerAsync(tenant, identity, ct);
            if (user is null) return Results.Forbid();
            var session = await capture.FindSessionAsync(tenant.Current.TenantId, sessionId, ct);
            if (session is null) return Results.NotFound();
            if (!await DocumentEndpoints.CanAccessRoomAsync(tenant, user, session.RoomId, saasAccess, deployment, ct))
                return Results.Json(new { error = "RoomAccessDenied" }, statusCode: StatusCodes.Status403Forbidden);
            var page = (await capture.ListPagesAsync(tenant.Current.TenantId, sessionId, ct))
                .SingleOrDefault(item => item.PageId == pageId);
            if (page is null) return Results.NotFound();
            await using var output = new MemoryStream();
            await objectStore.CopyToAsync(session.TenantId, PageLocator(page), output, ct);
            return Results.Bytes(output.ToArray(), page.MediaType, page.FileName, enableRangeProcessing: false);
        });
        captureApi.MapPost("/sessions/{sessionId:guid}/complete", async (
            Guid sessionId, CompleteInteractiveCaptureSessionRequest request, ITenantContextAccessor tenant,
            IIdentityResolver identity, ICaptureRepository capture, IDocumentJobQueue jobs, IAuditTrail audit,
            ISaasAdministrationRepository saasAccess, DeploymentProfile deployment, CancellationToken ct) =>
        {
            var user = await ResolveCaptureManagerAsync(tenant, identity, ct);
            if (user is null) return Results.Forbid();
            var current = await capture.FindSessionAsync(tenant.Current.TenantId, sessionId, ct);
            if (current is null) return Results.NotFound();
            if (current.Status != CaptureSessionStatus.Open)
                return Results.Conflict(new { error = "CaptureSessionNotOpen" });
            if (!await DocumentEndpoints.CanAccessRoomAsync(tenant, user, current.RoomId, saasAccess, deployment, ct))
                return Results.Json(new { error = "RoomAccessDenied" }, statusCode: StatusCodes.Status403Forbidden);
            var available = await capture.ListPagesAsync(current.TenantId, sessionId, ct);
            CapturePagePlanItem[]? storedPlan = null;
            if (request.Pages is null && current.ScannerSettings.TryGetValue(CaptureSessionSettings.PagePlan, out var storedPlanJson))
            {
                try { storedPlan = System.Text.Json.JsonSerializer.Deserialize<CapturePagePlanItem[]>(storedPlanJson); }
                catch (System.Text.Json.JsonException) { return Results.Conflict(new { error = "CaptureStoredPagePlanInvalid" }); }
            }
            var plan = request.Pages?.ToArray() ?? storedPlan ?? available
                .Select(page => new CapturePagePlanItem(page.PageId, 0)).ToArray();
            if (plan.Length == 0 || plan.Length > 10000 ||
                plan.Select(item => item.PageId).Distinct().Count() != plan.Length)
                return Results.BadRequest(new { error = "CapturePagePlanInvalid" });
            var manualGroups = plan.Any(item => item.DocumentGroup is not null);
            if (manualGroups && (plan.Any(item => item.DocumentGroup is null) ||
                !ValidManualDocumentGroups(plan.Select(item => item.DocumentGroup!.Value))))
                return Results.BadRequest(new { error = "CaptureDocumentGroupsInvalid" });
            var availableById = available.ToDictionary(page => page.PageId);
            foreach (var item in plan)
            {
                if (!availableById.TryGetValue(item.PageId, out var page) ||
                    item.RotationDegrees is not (0 or 90 or 180 or 270))
                    return Results.BadRequest(new { error = "CapturePagePlanInvalid" });
                if (item.RotationDegrees != 0 && page.MediaType is not ("image/jpeg" or "image/png" or "image/tiff"))
                    return Results.BadRequest(new { error = "CapturePageRotationUnsupported" });
            }
            var plannedPages = plan.Select(item => new PlannedCapturePage(
                availableById[item.PageId], item.RotationDegrees, item.DocumentGroup)).ToArray();
            var sourceFinalization = await FinalizeUploadedFolderSourceAsync(current, plannedPages, capture, ct);
            if (sourceFinalization is { DuplicateSuppressed: true })
            {
                await AppendDuplicateSourceAuditAsync(audit, sourceFinalization, user.UserId, ct);
                return Results.Ok(sourceFinalization.Session);
            }
            var planJson = System.Text.Json.JsonSerializer.Serialize(plan);
            var session = await capture.QueueSessionAsync(current.TenantId, sessionId, current.PageCount, planJson, ct);
            var job = new DocumentProcessingJob(Guid.NewGuid(), session.TenantId, session.InitiatedBy,
                DocumentJobType.BatchScanImport, sessionId.ToString("N"), null,
                new Dictionary<string, string> { ["captureSessionId"] = sessionId.ToString() },
                DateTimeOffset.UtcNow, Priority: 25);
            await jobs.EnqueueAsync(job, ct);
            await audit.AppendAsync(new AuditEvent(Guid.NewGuid(), session.TenantId, user.UserId,
                AuditAction.CaptureSessionQueued, "CaptureSession", sessionId.ToString(), true, null,
                new Dictionary<string, string>
                {
                    ["jobId"] = job.JobId.ToString(),
                    ["capturedPageCount"] = current.PageCount.ToString(),
                    ["selectedPageCount"] = plan.Length.ToString(),
                    ["reordered"] = (!plan.Select(item => item.PageId).SequenceEqual(available.Select(page => page.PageId))).ToString(),
                    ["rotatedPageCount"] = plan.Count(item => item.RotationDegrees != 0).ToString(),
                    ["manualDocumentCount"] = manualGroups ? plan.Select(item => item.DocumentGroup).Distinct().Count().ToString() : "0"
                }, DateTimeOffset.UtcNow), ct);
            return Results.Accepted($"/api/capture/sessions/{sessionId}", session);
        });
        captureApi.MapPost("/sessions/{sessionId:guid}/scan-more", async (
            Guid sessionId, ITenantContextAccessor tenant, IIdentityResolver identity, ICaptureRepository capture,
            ISaasAdministrationRepository saasAccess, DeploymentProfile deployment, CancellationToken ct) =>
        {
            var user = await ResolveCaptureManagerAsync(tenant, identity, ct);
            if (user is null) return Results.Forbid();
            var session = await capture.FindSessionAsync(tenant.Current.TenantId, sessionId, ct);
            if (session is null) return Results.NotFound();
            if (!await DocumentEndpoints.CanAccessRoomAsync(tenant, user, session.RoomId, saasAccess, deployment, ct))
                return Results.Json(new { error = "RoomAccessDenied" }, statusCode: StatusCodes.Status403Forbidden);
            return await capture.SetAgentAcquisitionStateAsync(session.TenantId, sessionId, false, ct)
                ? Results.NoContent()
                : Results.Conflict(new { error = "CaptureSessionNotOpen" });
        });
        captureApi.RequireAuthorizationIfKeycloak(configuration);

        var watchAgent = app.MapGroup("/api/capture-agent/watches");
        watchAgent.MapGet("/{watchId:guid}", async (
            Guid watchId, HttpRequest request, ICaptureRepository capture, CancellationToken ct) =>
        {
            var enrollment = await AuthenticateWatchAsync(request, capture, watchId, ct);
            if (enrollment is null) return Results.Unauthorized();
            var profile = await capture.FindProfileAsync(enrollment.TenantId, enrollment.ProfileId, ct);
            if (profile is not { IsEnabled: true, SourceKind: CaptureSourceKind.WatchedFolder })
                return Results.Conflict(new { error = "WatchedFolderProfileUnavailable" });
            return Results.Ok(new
            {
                enrollment.WatchId,
                enrollment.ProfileId,
                profile.Name,
                profile.ScannerSettings,
                profile.DocumentNamePattern
            });
        });
        watchAgent.MapPost("/{watchId:guid}/heartbeat", async (
            Guid watchId, WatchHeartbeatRequest report, HttpRequest request, ICaptureRepository capture,
            CancellationToken ct) =>
        {
            var enrollment = await AuthenticateWatchAsync(request, capture, watchId, ct);
            if (enrollment is null) return Results.Unauthorized();
            await capture.HeartbeatWatchAsync(watchId, enrollment.TenantId, report.Error, ct);
            return Results.NoContent();
        });
        watchAgent.MapPost("/{watchId:guid}/sessions", async (
            Guid watchId, CreateWatchedFolderSessionRequest request, HttpRequest httpRequest,
            ICaptureRepository capture, IDocumentTypeRepository documentTypes, IWorkflowRepository workflows,
            IAuditTrail audit, CancellationToken ct) =>
        {
            var enrollment = await AuthenticateWatchAsync(httpRequest, capture, watchId, ct);
            if (enrollment is null) return Results.Unauthorized();
            var profile = await capture.FindProfileAsync(enrollment.TenantId, enrollment.ProfileId, ct);
            if (profile is null) return Results.Conflict(new { error = "WatchedFolderProfileUnavailable" });
            try
            {
                var created = await CreateWatchedFolderSessionAsync(enrollment, profile, request,
                    capture, documentTypes, workflows, ct);
                await audit.AppendAsync(new AuditEvent(Guid.NewGuid(), enrollment.TenantId, enrollment.CreatedBy,
                    created.AlreadyExisted ? AuditAction.CaptureSourceDuplicateSuppressed : AuditAction.CaptureSessionCreated,
                    "CaptureSession", created.Session.SessionId.ToString(), true, null,
                    new Dictionary<string, string>
                    {
                        ["profileId"] = profile.ProfileId.ToString(),
                        ["watchId"] = watchId.ToString(),
                        ["sourceFingerprint"] = request.SourceFingerprint,
                        ["uploadRequired"] = created.UploadRequired.ToString(),
                        ["sourceMetadataFieldCount"] = (request.SourceMetadata?.Count ?? 0).ToString()
                    }, DateTimeOffset.UtcNow), ct);
                var payload = new
                {
                    session = created.Session,
                    agentToken = created.AgentToken,
                    created.AlreadyExisted,
                    created.UploadRequired
                };
                return created.AlreadyExisted
                    ? Results.Ok(payload)
                    : Results.Created($"/api/capture/sessions/{created.Session.SessionId}", payload);
            }
            catch (ArgumentException)
            {
                const string message = "The watched-folder batch is invalid.";
                await capture.HeartbeatWatchAsync(watchId, enrollment.TenantId, message, ct);
                return Results.BadRequest(new { error = "WatchedFolderBatchInvalid", message });
            }
            catch (CaptureStateException)
            {
                const string message = "The watched-folder profile is unavailable.";
                await capture.HeartbeatWatchAsync(watchId, enrollment.TenantId, message, ct);
                return Results.Conflict(new { error = "WatchedFolderProfileUnavailable", message });
            }
        });

        var agent = app.MapGroup("/api/capture-agent/sessions");
        agent.MapGet("/{sessionId:guid}", async (
            Guid sessionId, HttpRequest request, ICaptureRepository capture, CancellationToken ct) =>
        {
            var session = await AuthenticateAgentAsync(request, capture, sessionId, ct);
            if (session is null) return Results.Unauthorized();
            return Results.Ok(new
            {
                session.SessionId,
                session.SourceKind,
                session.ExpectedPageCount,
                session.PageCount,
                session.ExpiresAt,
                session.ScannerSettings
            });
        });

        agent.MapPost("/{sessionId:guid}/fail", async (
            Guid sessionId, ReportCaptureAgentFailureRequest report, HttpRequest request,
            ICaptureRepository capture, IAuditTrail audit, CancellationToken ct) =>
        {
            var session = await AuthenticateAgentAsync(request, capture, sessionId, ct);
            if (session is null) return Results.Unauthorized();
            var code = string.IsNullOrWhiteSpace(report.FailureCode) ? "CaptureAgentFailed" : report.FailureCode.Trim();
            var message = string.IsNullOrWhiteSpace(report.FailureMessage)
                ? "The local capture agent could not complete the scan."
                : report.FailureMessage.Trim();
            if (code.Length > 100 || message.Length > 1000)
                return Results.BadRequest(new { error = "CaptureAgentFailureInvalid" });
            if (!await capture.FailAgentSessionAsync(session.TenantId, sessionId, code, message, ct))
                return Results.Conflict(new { error = "CaptureSessionNotOpen" });
            await audit.AppendAsync(new AuditEvent(Guid.NewGuid(), session.TenantId, session.InitiatedBy,
                AuditAction.CaptureSessionFailed, "CaptureSession", sessionId.ToString(), false, code,
                new Dictionary<string, string> { ["source"] = "CaptureAgent" },
                DateTimeOffset.UtcNow), ct);
            return Results.NoContent();
        });
        agent.MapPost("/{sessionId:guid}/acquisition-complete", async (
            Guid sessionId, HttpRequest request, ICaptureRepository capture, CancellationToken ct) =>
        {
            var session = await AuthenticateAgentAsync(request, capture, sessionId, ct);
            if (session is null) return Results.Unauthorized();
            return await capture.SetAgentAcquisitionStateAsync(session.TenantId, sessionId, true, ct)
                ? Results.NoContent()
                : Results.Conflict(new { error = "CaptureSessionNotOpen" });
        });

        agent.MapPost("/{sessionId:guid}/uploads", async (
            Guid sessionId, BeginCaptureUploadRequest body, HttpRequest request,
            ICaptureRepository capture, ICaptureResumableUploadRepository uploads, CancellationToken ct) =>
        {
            var session = await AuthenticateAgentAsync(request, capture, sessionId, ct);
            if (session is null) return Results.Unauthorized();
            if (body.Ordinal is <= 0 or > 10000 || body.TotalBytes is <= 0 or > MaximumPageBytes)
                return Results.BadRequest(new { error = "CaptureUploadInvalid" });
            var mediaType = body.MediaType?.Split(';', 2)[0].Trim() ?? string.Empty;
            if (!SupportedPageMediaTypes.Contains(mediaType))
                return Results.Json(new { error = "CapturePageTypeUnsupported" }, statusCode: StatusCodes.Status415UnsupportedMediaType);
            var fileName = Path.GetFileName(body.FileName);
            if (string.IsNullOrWhiteSpace(fileName) || fileName.Length > 512)
                return Results.BadRequest(new { error = "CaptureFileNameInvalid" });
            var upload = await uploads.BeginAsync(new CaptureResumableUpload(
                Guid.NewGuid(), session.TenantId, sessionId, body.Ordinal, fileName, mediaType,
                body.TotalBytes, 0, "Open", session.ExpiresAt, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow), ct);
            return Results.Ok(new { upload, chunkSizeBytes = ResumableChunkBytes });
        });

        agent.MapPut("/{sessionId:guid}/uploads/{uploadId:guid}/chunks/{offset:long}", async (
            Guid sessionId, Guid uploadId, long offset, HttpRequest request, ICaptureRepository capture,
            ICaptureResumableUploadRepository uploads, IEncryptedObjectStore objectStore, CancellationToken ct) =>
        {
            var session = await AuthenticateAgentAsync(request, capture, sessionId, ct);
            if (session is null) return Results.Unauthorized();
            var upload = await uploads.FindAsync(session.TenantId, uploadId, ct);
            if (upload is null || upload.SessionId != sessionId) return Results.NotFound();
            if (request.ContentLength is null or <= 0 or > MaximumResumableChunkBytes)
                return Results.Json(new { error = "CaptureUploadChunkSizeInvalid" }, statusCode: StatusCodes.Status413PayloadTooLarge);
            var objectId = Guid.NewGuid();
            var objectKey = CaptureObjectKey.CreateUploadChunk(session.TenantId, sessionId, uploadId, objectId);
            var stored = await objectStore.PutAsync(session.TenantId, objectKey, request.Body, ct);
            try
            {
                var appended = await uploads.AppendChunkAsync(new AppendCaptureUploadChunkCommand(
                    uploadId, session.TenantId, offset, checked((int)stored.PlaintextSizeBytes), stored.StorageId,
                    stored.ObjectKey, stored.EncryptionKeyId, stored.CiphertextSizeBytes, stored.PlaintextSha256), ct);
                if (appended.AlreadyExisted) await objectStore.DeleteAsync(session.TenantId, objectKey, CancellationToken.None);
                return Results.Ok(new { appended.Upload, chunkSizeBytes = ResumableChunkBytes });
            }
            catch
            {
                await objectStore.DeleteAsync(session.TenantId, objectKey, CancellationToken.None);
                throw;
            }
        }).DisableAntiforgery();

        agent.MapPost("/{sessionId:guid}/uploads/{uploadId:guid}/complete", async (
            Guid sessionId, Guid uploadId, HttpRequest request, ICaptureRepository capture,
            ICaptureResumableUploadRepository uploads, IEncryptedObjectStore objectStore,
            IAuditTrail audit, CancellationToken ct) =>
        {
            var session = await AuthenticateAgentAsync(request, capture, sessionId, ct);
            if (session is null) return Results.Unauthorized();
            var upload = await uploads.FindAsync(session.TenantId, uploadId, ct);
            if (upload is null || upload.SessionId != sessionId) return Results.NotFound();
            if (upload.Status == "Completed")
            {
                var existing = (await capture.ListPagesAsync(session.TenantId, sessionId, ct))
                    .SingleOrDefault(page => page.Ordinal == upload.Ordinal);
                return existing is null ? Results.Conflict(new { error = "CaptureUploadCompletionInvalid" }) : Results.Ok(existing);
            }
            if (!await uploads.TryBeginCompletionAsync(session.TenantId, uploadId, ct))
                return Results.Conflict(new { error = "CaptureUploadIncomplete", receivedBytes = upload.ReceivedBytes, totalBytes = upload.TotalBytes });
            var chunks = await uploads.ListChunksAsync(session.TenantId, uploadId, ct);
            try
            {
                var pipe = new Pipe(new PipeOptions(pauseWriterThreshold: 8 * 1024 * 1024, resumeWriterThreshold: 4 * 1024 * 1024));
                var producer = ProduceCaptureUploadAsync(pipe.Writer, session.TenantId, upload, chunks, objectStore, ct);
                await using var source = pipe.Reader.AsStream();
                var committed = await StoreAndCommitPageAsync(session, upload.Ordinal, upload.FileName, upload.MediaType,
                    source, capture, objectStore, audit, ct);
                await producer;
                await uploads.CompleteAsync(session.TenantId, uploadId, ct);
                foreach (var chunk in chunks)
                    await objectStore.DeleteAsync(session.TenantId, chunk.ObjectKey, CancellationToken.None);
                return Results.Ok(committed);
            }
            catch
            {
                await uploads.ResetCompletionAsync(session.TenantId, uploadId, CancellationToken.None);
                throw;
            }
        }).DisableAntiforgery();

        agent.MapPost("/{sessionId:guid}/pages/{ordinal:int}/remote", async (
            Guid sessionId, int ordinal, ImportRemoteCapturePageRequest body, HttpRequest request,
            ICaptureRepository capture, IEncryptedObjectStore objectStore, IAuditTrail audit,
            IHttpClientFactory httpClientFactory, CancellationToken ct) =>
        {
            var session = await AuthenticateAgentAsync(request, capture, sessionId, ct);
            if (session is null) return Results.Unauthorized();
            if (!remoteImportEnabled) return Results.Json(new { error = "CaptureRemoteImportDisabled" }, statusCode: StatusCodes.Status403Forbidden);
            if (ordinal is <= 0 or > 10000 || !Uri.TryCreate(body.Uri, UriKind.Absolute, out var uri) ||
                uri.Scheme != Uri.UriSchemeHttps || !string.IsNullOrEmpty(uri.UserInfo) || !string.IsNullOrEmpty(uri.Fragment) ||
                !RemoteHostAllowed(uri.Host, remoteImportAllowedHosts) || !await ResolvesToPublicAddressAsync(uri.Host, ct))
                return Results.BadRequest(new { error = "CaptureRemoteReferenceInvalid" });
            var mediaType = body.MediaType?.Split(';', 2)[0].Trim() ?? string.Empty;
            if (!SupportedPageMediaTypes.Contains(mediaType))
                return Results.Json(new { error = "CapturePageTypeUnsupported" }, statusCode: StatusCodes.Status415UnsupportedMediaType);
            var fileName = Path.GetFileName(body.FileName);
            if (string.IsNullOrWhiteSpace(fileName) || fileName.Length > 512)
                return Results.BadRequest(new { error = "CaptureFileNameInvalid" });
            using var remoteRequest = new HttpRequestMessage(HttpMethod.Get, uri);
            remoteRequest.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(mediaType));
            HttpResponseMessage response;
            try
            {
                response = await httpClientFactory.CreateClient("CaptureRemoteImport")
                    .SendAsync(remoteRequest, HttpCompletionOption.ResponseHeadersRead, ct);
            }
            catch (HttpRequestException)
            {
                return Results.BadRequest(new { error = "CaptureRemoteFetchFailed" });
            }
            catch (TaskCanceledException) when (!ct.IsCancellationRequested)
            {
                return Results.BadRequest(new { error = "CaptureRemoteFetchTimedOut" });
            }
            using (response)
            {
            if (!response.IsSuccessStatusCode)
                return Results.BadRequest(new { error = "CaptureRemoteFetchFailed", statusCode = (int)response.StatusCode });
            if (response.Content.Headers.ContentLength is null or <= 0 or > MaximumPageBytes)
                return Results.Json(new { error = "CaptureRemoteContentLengthInvalid" }, statusCode: StatusCodes.Status413PayloadTooLarge);
            await using var remoteStream = await response.Content.ReadAsStreamAsync(ct);
            try
            {
                var committed = await StoreAndCommitPageAsync(session, ordinal, fileName, mediaType,
                    remoteStream, capture, objectStore, audit, ct, body.ExpectedSha256);
                return Results.Ok(committed);
            }
            catch (InvalidDataException)
            {
                return Results.BadRequest(new { error = "CaptureRemoteIntegrityMismatch" });
            }
            }
        }).DisableAntiforgery();

        agent.MapPut("/{sessionId:guid}/pages/{ordinal:int}", async (
            Guid sessionId, int ordinal, HttpRequest request, ICaptureRepository capture,
            IEncryptedObjectStore objectStore, IAuditTrail audit, CancellationToken ct) =>
        {
            var session = await AuthenticateAgentAsync(request, capture, sessionId, ct);
            if (session is null) return Results.Unauthorized();
            if (ordinal is <= 0 or > 10000) return Results.BadRequest(new { error = "PageOrdinalInvalid" });
            if (request.ContentLength is null or <= 0) return Results.BadRequest(new { error = "PageContentRequired" });
            if (request.ContentLength > MaximumPageBytes)
                return Results.Json(new { error = "CapturePageTooLarge" }, statusCode: StatusCodes.Status413PayloadTooLarge);
            var mediaType = request.ContentType?.Split(';', 2)[0].Trim() ?? "application/octet-stream";
            if (!SupportedPageMediaTypes.Contains(mediaType))
                return Results.Json(new { error = "CapturePageTypeUnsupported" }, statusCode: StatusCodes.Status415UnsupportedMediaType);
            var encodedFileName = request.Headers[CaptureFileNameHeader.EncodedHeaderName].ToString();
            string suppliedFileName;
            if (!string.IsNullOrWhiteSpace(encodedFileName))
            {
                if (!CaptureFileNameHeader.TryDecode(encodedFileName, out suppliedFileName))
                    return Results.BadRequest(new { error = "CaptureFileNameInvalid" });
            }
            else
            {
                suppliedFileName = request.Headers["X-Contentverse-File-Name"].ToString();
            }
            var fileName = Path.GetFileName(suppliedFileName);
            if (string.IsNullOrWhiteSpace(fileName)) fileName = $"page-{ordinal:D6}{ExtensionFor(mediaType)}";
            if (fileName.Length > 512) return Results.BadRequest(new { error = "CaptureFileNameInvalid" });

            var committed = await StoreAndCommitPageAsync(session, ordinal, fileName, mediaType,
                request.Body, capture, objectStore, audit, ct);
            return Results.Ok(committed);
        }).DisableAntiforgery();

        agent.MapPost("/{sessionId:guid}/complete", async (
            Guid sessionId, CompleteCaptureSessionRequest request, HttpRequest httpRequest,
            ICaptureRepository capture, IDocumentJobQueue jobs, IAuditTrail audit, CancellationToken ct) =>
        {
            var authenticated = await AuthenticateAgentAsync(httpRequest, capture, sessionId, ct);
            if (authenticated is null) return Results.Unauthorized();
            if (request.ExpectedPageCount is <= 0 or > 10000)
                return Results.BadRequest(new { error = "ExpectedPageCountInvalid" });
            var pages = await capture.ListPagesAsync(authenticated.TenantId, sessionId, ct);
            if (pages.Count != request.ExpectedPageCount ||
                !pages.Select(page => page.Ordinal).SequenceEqual(Enumerable.Range(1, pages.Count)))
                return Results.Conflict(new { error = "CapturePageCountMismatch" });
            var sourceFinalization = await FinalizeUploadedFolderSourceAsync(authenticated,
                pages.Select(page => new PlannedCapturePage(page, 0, null)).ToArray(), capture, ct);
            if (sourceFinalization is { DuplicateSuppressed: true })
            {
                await AppendDuplicateSourceAuditAsync(audit, sourceFinalization, authenticated.InitiatedBy, ct);
                return Results.Ok(sourceFinalization.Session);
            }
            var session = await capture.QueueSessionAsync(authenticated.TenantId, sessionId, request.ExpectedPageCount, null, ct);
            var job = new DocumentProcessingJob(Guid.NewGuid(), session.TenantId, session.InitiatedBy,
                DocumentJobType.BatchScanImport, sessionId.ToString("N"), null,
                new Dictionary<string, string> { ["captureSessionId"] = sessionId.ToString() },
                DateTimeOffset.UtcNow, Priority: 25);
            await jobs.EnqueueAsync(job, ct);
            await audit.AppendAsync(new AuditEvent(Guid.NewGuid(), session.TenantId, session.InitiatedBy,
                AuditAction.CaptureSessionQueued, "CaptureSession", sessionId.ToString(), true, null,
                new Dictionary<string, string>
                {
                    ["jobId"] = job.JobId.ToString(),
                    ["pageCount"] = session.PageCount.ToString()
                }, DateTimeOffset.UtcNow), ct);
            return Results.Accepted($"/api/capture/sessions/{sessionId}", session);
        }).DisableAntiforgery();

        return app;
    }

    private static async ValueTask<ApplicationUser?> ResolveCaptureManagerAsync(
        ITenantContextAccessor tenant, IIdentityResolver identity, CancellationToken ct)
    {
        var user = await DocumentEndpoints.ResolveActiveUserAsync(tenant, identity, ct);
        return user is not null && user.CanManageDocuments() ? user : null;
    }

    private static bool ValidManifestIdentifier(string value, int maximumLength) =>
        !string.IsNullOrWhiteSpace(value) && value.Trim().Length <= maximumLength &&
        !value.Any(character => character is '\0' or '\r' or '\n');

    private static bool SafeManifestRelativePath(string value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 1000 || Path.IsPathRooted(value) || value.Contains('\0'))
            return false;
        var normalized = value.Replace('\\', '/');
        var hasWindowsDrive = normalized.Length >= 3 && char.IsLetter(normalized[0]) &&
            normalized[1] == ':' && normalized[2] == '/';
        return !hasWindowsDrive && !normalized.StartsWith('/') &&
            normalized.Split('/').All(segment => segment is not ("" or "." or ".."));
    }

    private static async ValueTask<CaptureSourceFinalizationResult?> FinalizeUploadedFolderSourceAsync(
        CaptureSession session, IReadOnlyList<PlannedCapturePage> pages, ICaptureRepository capture,
        CancellationToken cancellationToken)
    {
        if (session.SourceKind == CaptureSourceKind.WatchedFolder ||
            !CaptureSessionSettings.UsesSingleDocumentGrouping(session) ||
            !session.ScannerSettings.TryGetValue(CaptureSessionSettings.SourceFolderName, out var sourceName) ||
            !session.ScannerSettings.TryGetValue(CaptureSessionSettings.SourceRelativePath, out var relativePath) ||
            string.IsNullOrWhiteSpace(sourceName) || string.IsNullOrWhiteSpace(relativePath))
            return null;
        var fingerprint = CaptureSourceFingerprint.FromCommittedPages(session, pages);
        return await capture.FinalizeSourceIdentityAsync(session.TenantId, session.SessionId,
            fingerprint, sourceName, relativePath, cancellationToken);
    }

    private static ValueTask AppendDuplicateSourceAuditAsync(
        IAuditTrail audit, CaptureSourceFinalizationResult result, string userId,
        CancellationToken cancellationToken) =>
        audit.AppendAsync(new AuditEvent(Guid.NewGuid(), result.Session.TenantId, userId,
            AuditAction.CaptureSourceDuplicateSuppressed, "CaptureSession", result.Session.SessionId.ToString(),
            true, null, new Dictionary<string, string>
            {
                ["profileId"] = result.Session.ProfileId.ToString(),
                ["existingSessionId"] = result.ExistingSessionId?.ToString() ?? string.Empty,
                ["source"] = "UploadedFolder"
            }, DateTimeOffset.UtcNow), cancellationToken);

    private static async ValueTask<CaptureWatchEnrollment?> AuthenticateWatchAsync(
        HttpRequest request, ICaptureRepository capture, Guid watchId, CancellationToken ct)
    {
        var token = request.Headers[AgentTokenHeader].ToString();
        return string.IsNullOrWhiteSpace(token)
            ? null
            : await capture.AuthenticateWatchAsync(watchId, CaptureSecurity.HashAgentToken(token), ct);
    }

    private static async ValueTask<WatchedFolderSessionCreated> CreateWatchedFolderSessionAsync(
        CaptureWatchEnrollment enrollment,
        CaptureProfile profile,
        CreateWatchedFolderSessionRequest request,
        ICaptureRepository capture,
        IDocumentTypeRepository documentTypes,
        IWorkflowRepository workflows,
        CancellationToken ct)
    {
        if (!profile.IsEnabled || profile.SourceKind != CaptureSourceKind.WatchedFolder)
            throw new CaptureStateException("The watched-folder capture profile is disabled or unavailable.");
        if (request.ExpectedPageCount is <= 0 or > 10000)
            throw new ArgumentException("A watched-folder batch must contain between 1 and 10,000 files.");
        var sourceName = request.SourceName?.Trim() ?? string.Empty;
        var sourceRelativePath = request.SourceRelativePath?.Trim() ?? string.Empty;
        if (sourceName.Length is 0 or > 255 || sourceRelativePath.Length is 0 or > 1000 ||
            sourceName.Any(char.IsControl) || sourceName.IndexOfAny(['/', '\\', '\0']) >= 0 ||
            sourceRelativePath.Any(char.IsControl) || sourceRelativePath.Contains('\0'))
            throw new ArgumentException("Watched-folder source name or relative path is invalid.");
        var sourceFingerprint = request.SourceFingerprint?.Trim().ToLowerInvariant() ?? string.Empty;
        if (sourceFingerprint.Length != 64 || sourceFingerprint.Any(character =>
                character is not (>= '0' and <= '9') and not (>= 'a' and <= 'f')))
            throw new ArgumentException("Watched-folder source fingerprint must be a SHA-256 value.");

        var settings = new Dictionary<string, string>(profile.ScannerSettings, StringComparer.OrdinalIgnoreCase)
        {
            [CaptureSessionSettings.GroupingMode] = CaptureSessionSettings.SingleDocumentGrouping,
            [CaptureSessionSettings.SourceFolderName] = sourceName,
            [CaptureSessionSettings.SourceRelativePath] = sourceRelativePath
        };
        var sessionProfile = profile with { DocumentNamePattern = "{sourceFolderName}", ScannerSettings = settings };
        var availableTypes = await documentTypes.ListAvailableAsync(enrollment.TenantId, profile.RoomId, ct);
        var primaryType = availableTypes.SingleOrDefault(item => item.DocumentTypeId == profile.DocumentTypeId)
            ?? throw new CaptureStateException("The watched-folder Document Type is unavailable.");

        var primaryFolderFields = primaryType.Fields
            .Where(field => !field.IsRetired && field.FieldType != DocumentMetadataFieldType.AutoSequence)
            .ToDictionary(field => field.FieldKey, StringComparer.OrdinalIgnoreCase);
        IEnumerable<string> allowedFieldKeys = primaryFolderFields.Keys;
        if (CaptureSessionSettings.UsesMixedDocumentTypes(settings))
        {
            var commonKeys = allowedFieldKeys.ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var eligibleType in availableTypes.Where(item => item.DocumentTypeId != primaryType.DocumentTypeId))
                commonKeys.IntersectWith(eligibleType.Fields.Where(field => !field.IsRetired &&
                    field.FieldType != DocumentMetadataFieldType.AutoSequence &&
                    primaryFolderFields.TryGetValue(field.FieldKey, out var primaryField) &&
                    primaryField.FieldType == field.FieldType).Select(field => field.FieldKey));
            allowedFieldKeys = commonKeys;
        }
        var mapped = CaptureFolderImportSettings.ResolveMetadata(settings, sourceRelativePath, allowedFieldKeys);
        var sidecar = NormalizeSourceMetadata(primaryType, request.SourceMetadata, allowedFieldKeys);
        if (mapped.Count > 0 || sidecar.Count > 0)
        {
            var metadata = new Dictionary<string, string?>(profile.DefaultMetadata, StringComparer.OrdinalIgnoreCase);
            foreach (var item in mapped) metadata[item.Key] = item.Value;
            foreach (var item in sidecar) metadata[item.Key] = item.Value;
            sessionProfile = sessionProfile with { DefaultMetadata = metadata };
        }

        int? workflowVersion = null;
        if (profile.WorkflowId is Guid workflowId)
            workflowVersion = (await workflows.ListDocumentTypeAssignmentsAsync(
                enrollment.TenantId, profile.DocumentTypeId, ct))
                .Where(item => item.WorkflowId == workflowId).Select(item => (int?)item.WorkflowVersionNumber)
                .SingleOrDefault() ?? throw new CaptureStateException("The watched-folder workflow is unavailable.");

        if (CaptureSessionSettings.UsesMixedDocumentTypes(settings))
        {
            var snapshots = new List<CaptureDocumentTypeSnapshot>(availableTypes.Count);
            foreach (var eligibleType in availableTypes)
            {
                var selectedWorkflowId = eligibleType.DocumentTypeId == profile.DocumentTypeId
                    ? profile.WorkflowId : eligibleType.DefaultWorkflowId;
                int? selectedVersion = eligibleType.DocumentTypeId == profile.DocumentTypeId ? workflowVersion : null;
                if (selectedWorkflowId is Guid otherWorkflowId && selectedVersion is null)
                    selectedVersion = (await workflows.ListDocumentTypeAssignmentsAsync(
                        enrollment.TenantId, eligibleType.DocumentTypeId, ct))
                        .Where(item => item.WorkflowId == otherWorkflowId)
                        .Select(item => (int?)item.WorkflowVersionNumber).SingleOrDefault();
                snapshots.Add(new CaptureDocumentTypeSnapshot(eligibleType.DocumentTypeId, eligibleType.RowVersion,
                    eligibleType.TypeCode, eligibleType.Name, selectedVersion is null ? null : selectedWorkflowId,
                    selectedVersion));
            }
            settings[CaptureSessionSettings.DocumentTypeSnapshots] =
                System.Text.Json.JsonSerializer.Serialize(snapshots);
            sessionProfile = sessionProfile with { ScannerSettings = settings };
        }

        var sessionId = Guid.NewGuid();
        var sessionToken = CaptureSecurity.CreateAgentToken();
        var sourceResult = await capture.CreateSourceSessionAsync(new CreateCaptureSessionCommand(
            sessionId, enrollment.TenantId, sessionProfile, primaryType.RowVersion, workflowVersion,
            enrollment.CreatedBy, CaptureSecurity.HashAgentToken(sessionToken), request.ExpectedPageCount,
            DateTimeOffset.UtcNow.AddHours(2)),
            new CaptureSourceIdentity(sourceFingerprint, sourceName, sourceRelativePath, enrollment.WatchId), ct);
        return new WatchedFolderSessionCreated(sourceResult.Session, sessionToken,
            sourceResult.AlreadyExisted, sourceResult.UploadRequired);
    }

    private static IReadOnlyDictionary<string, string?> NormalizeSourceMetadata(
        DocumentTypeDefinition documentType,
        IReadOnlyDictionary<string, string?>? sourceMetadata,
        IEnumerable<string> allowedFieldKeys)
    {
        if (sourceMetadata is not { Count: > 0 }) return new Dictionary<string, string?>();
        if (sourceMetadata.Count > CaptureSidecarMetadata.MaximumFields)
            throw new ArgumentException("Source metadata cannot contain more than 100 fields.");
        var allowed = allowedFieldKeys.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var disallowed = sourceMetadata.Keys.FirstOrDefault(key => !allowed.Contains(key));
        if (disallowed is not null)
            throw new ArgumentException($"Metadata field '{disallowed}' is not available for every eligible Document Type.");
        var fields = documentType.Fields.Where(field => !field.IsRetired)
            .ToDictionary(field => field.FieldKey, StringComparer.OrdinalIgnoreCase);
        var normalizedInput = sourceMetadata.Select(item => new DocumentMetadataInput(
            item.Key, NormalizeSourceMetadataValue(fields[item.Key], item.Value))).ToArray();
        var validated = DocumentMetadataValueValidator.Validate(documentType,
            normalizedInput,
            requireRequiredFields: false);
        return validated.ToDictionary(item => item.FieldKey, item => item.ValueJson, StringComparer.OrdinalIgnoreCase);
    }

    private static string? NormalizeSourceMetadataValue(
        DocumentMetadataFieldDefinition field, string? valueJson)
    {
        if (string.IsNullOrWhiteSpace(valueJson)) return valueJson;
        try
        {
            using var value = System.Text.Json.JsonDocument.Parse(valueJson);
            if (value.RootElement.ValueKind != System.Text.Json.JsonValueKind.String) return valueJson;
            var text = value.RootElement.GetString()?.Trim() ?? string.Empty;
            if (field.FieldType == DocumentMetadataFieldType.Checkbox)
                return text.ToLowerInvariant() switch
                {
                    "true" or "yes" or "y" or "1" or "checked" => "true",
                    "false" or "no" or "n" or "0" or "unchecked" => "false",
                    _ => valueJson
                };
            if (field.FieldType == DocumentMetadataFieldType.MultiSelect)
                return System.Text.Json.JsonSerializer.Serialize(
                    text.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
            return valueJson;
        }
        catch (System.Text.Json.JsonException)
        {
            return valueJson;
        }
    }

    private static async ValueTask<CapturePageCommitResult> StoreAndCommitPageAsync(
        CaptureSession session, int ordinal, string fileName, string mediaType, Stream content,
        ICaptureRepository capture, IEncryptedObjectStore objectStore, IAuditTrail audit,
        CancellationToken ct, string? expectedSha256 = null)
    {
        var objectKey = CaptureObjectKey.Create(session.TenantId, session.SessionId, Guid.NewGuid());
        var stored = await objectStore.PutAsync(session.TenantId, objectKey, content, ct);
        if (stored.PlaintextSizeBytes is <= 0 or > MaximumPageBytes ||
            (!string.IsNullOrWhiteSpace(expectedSha256) &&
             !stored.PlaintextSha256.Equals(expectedSha256.Trim(), StringComparison.OrdinalIgnoreCase)))
        {
            await objectStore.DeleteAsync(session.TenantId, objectKey, CancellationToken.None);
            throw new InvalidDataException("Capture content failed size or SHA-256 validation.");
        }
        CapturePageCommitResult committed;
        try
        {
            committed = await capture.CommitPageAsync(new CommitCapturePageCommand(
                Guid.NewGuid(), session.SessionId, session.TenantId, ordinal, fileName, mediaType,
                stored.StorageId, stored.ObjectKey, stored.EncryptionKeyId, stored.PlaintextSizeBytes,
                stored.CiphertextSizeBytes, stored.PlaintextSha256, DateTimeOffset.UtcNow), ct);
        }
        catch
        {
            await objectStore.DeleteAsync(session.TenantId, objectKey, CancellationToken.None);
            throw;
        }
        if (committed.AlreadyExisted)
            await objectStore.DeleteAsync(session.TenantId, objectKey, CancellationToken.None);
        else
            await audit.AppendAsync(new AuditEvent(Guid.NewGuid(), session.TenantId, session.InitiatedBy,
                AuditAction.CapturePageReceived, "CaptureSession", session.SessionId.ToString(), true, null,
                new Dictionary<string, string>
                {
                    ["ordinal"] = ordinal.ToString(),
                    ["sha256"] = committed.Page.PlaintextSha256,
                    ["sizeBytes"] = committed.Page.PlaintextSizeBytes.ToString()
                }, DateTimeOffset.UtcNow), ct);
        return committed;
    }

    private static async Task ProduceCaptureUploadAsync(
        PipeWriter writer, string tenantId, CaptureResumableUpload upload,
        IReadOnlyList<CaptureUploadChunk> chunks, IEncryptedObjectStore objectStore, CancellationToken ct)
    {
        Exception? error = null;
        try
        {
            long expectedOffset = 0;
            await using var destination = writer.AsStream(leaveOpen: true);
            foreach (var chunk in chunks)
            {
                if (chunk.ByteOffset != expectedOffset || chunk.StorageId != objectStore.StorageId)
                    throw new InvalidDataException("Resumable upload chunks are incomplete or belong to another storage provider.");
                var locator = new ArtifactStorageLocator(
                    upload.UploadId, tenantId, chunk.StorageId, chunk.ObjectKey, chunk.EncryptionKeyId,
                    upload.MediaType, upload.FileName, chunk.LengthBytes, chunk.PlaintextSha256);
                await objectStore.CopyToAsync(tenantId, locator, destination, ct);
                expectedOffset += chunk.LengthBytes;
            }
            if (expectedOffset != upload.TotalBytes)
                throw new InvalidDataException("Resumable upload chunks do not match the declared content length.");
            await destination.FlushAsync(ct);
        }
        catch (Exception exception) { error = exception; throw; }
        finally { await writer.CompleteAsync(error); }
    }

    private static bool RemoteHostAllowed(string host, IReadOnlyList<string> allowedHosts) =>
        allowedHosts.Any(pattern => pattern.StartsWith("*.", StringComparison.Ordinal)
            ? host.EndsWith(pattern[1..], StringComparison.OrdinalIgnoreCase) && host.Length > pattern.Length - 1
            : host.Equals(pattern, StringComparison.OrdinalIgnoreCase));

    private static async ValueTask<bool> ResolvesToPublicAddressAsync(string host, CancellationToken ct)
    {
        try
        {
            var addresses = await Dns.GetHostAddressesAsync(host, ct);
            return addresses.Length > 0 && addresses.All(IsPublicAddress);
        }
        catch (Exception exception) when (exception is SocketException or ArgumentException) { return false; }
    }

    private static bool IsPublicAddress(IPAddress address)
    {
        if (IPAddress.IsLoopback(address) || address.Equals(IPAddress.IPv6None) || address.IsIPv6LinkLocal ||
            address.IsIPv6SiteLocal || address.IsIPv6Multicast)
            return false;
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        if (address.AddressFamily != AddressFamily.InterNetwork)
        {
            var ipv6 = address.GetAddressBytes();
            return (ipv6[0] & 0xfe) != 0xfc;
        }
        var bytes = address.GetAddressBytes();
        return bytes[0] != 0 && bytes[0] != 10 && bytes[0] != 127 &&
               !(bytes[0] == 169 && bytes[1] == 254) &&
               !(bytes[0] == 172 && bytes[1] is >= 16 and <= 31) &&
               !(bytes[0] == 192 && bytes[1] == 168) &&
               !(bytes[0] == 100 && bytes[1] is >= 64 and <= 127) &&
               !(bytes[0] == 198 && bytes[1] is 18 or 19) &&
               !(bytes[0] >= 224);
    }

    private static async ValueTask<CaptureSession?> AuthenticateAgentAsync(
        HttpRequest request, ICaptureRepository capture, Guid sessionId, CancellationToken ct)
    {
        var token = request.Headers[AgentTokenHeader].ToString();
        if (string.IsNullOrWhiteSpace(token)) return null;
        try { return await capture.AuthenticateAgentAsync(sessionId, CaptureSecurity.HashAgentToken(token), ct); }
        catch (CaptureAuthenticationException) { return null; }
    }

    private static string ExtensionFor(string mediaType) => mediaType.ToLowerInvariant() switch
    {
        "image/jpeg" => ".jpg",
        "image/png" => ".png",
        "image/tiff" => ".tif",
        "application/pdf" => ".pdf",
        _ => ".bin"
    };

    private static ArtifactStorageLocator PageLocator(CapturePage page) => new(
        page.PageId, page.TenantId, page.StorageId, page.ObjectKey, page.EncryptionKeyId,
        page.MediaType, page.FileName, page.PlaintextSizeBytes, page.PlaintextSha256);

    private static bool CaptureAiCapabilityAllowed(
        CaptureAiProcessingPolicy policy, CaptureAiCapability capability) => capability switch
    {
        CaptureAiCapability.ClassifyDocument => policy.ClassifyDocuments,
        CaptureAiCapability.ExtractMetadata => policy.ExtractMetadata,
        CaptureAiCapability.QuestionAnswer => policy.CreateSemanticIndex,
        _ => false
    };

    private static IReadOnlyDictionary<string, string> EffectiveAiSettings(
        IReadOnlyDictionary<string, string> sessionSettings, IConfiguration configuration)
    {
        var settings = new Dictionary<string, string>(sessionSettings, StringComparer.OrdinalIgnoreCase);
        var profileLimit = CaptureSessionSettings.AiPolicy(sessionSettings).MaximumPagesPerRequest;
        var serverLimit = configuration.GetValue<int?>("CaptureAI:MaximumPagesPerRequest") ?? 20;
        if (serverLimit is < 1 or > 100)
            throw new ArgumentException("CaptureAI:MaximumPagesPerRequest must be between 1 and 100.");
        settings[CaptureSessionSettings.AiMaximumPagesPerRequest] = Math.Min(profileLimit, serverLimit).ToString();
        return settings;
    }

    private static IReadOnlyCollection<int>? SelectedPagePositions(
        IReadOnlyList<CapturePage> scopedPages, IReadOnlyCollection<int>? selectedPageOrdinals)
    {
        if (selectedPageOrdinals is null) return null;
        var positions = scopedPages.Select((page, index) => (page.Ordinal, Position: index + 1))
            .ToDictionary(item => item.Ordinal, item => item.Position);
        if (selectedPageOrdinals.Any(ordinal => !positions.ContainsKey(ordinal)))
            throw new ArgumentException("AI page selection contains a page outside the selected document candidate.");
        return selectedPageOrdinals.Select(ordinal => positions[ordinal]).ToArray();
    }

    private static async ValueTask<IReadOnlyDictionary<Guid, DocumentTypeDefinition>> LoadFrozenCaptureDocumentTypesAsync(
        CaptureSession session, IDocumentTypeRepository documentTypes, CancellationToken ct)
    {
        var snapshots = CaptureSessionSettings.UsesMixedDocumentTypes(session.ScannerSettings)
            ? CaptureDocumentTypeClassificationSettings.Snapshots(session.ScannerSettings)
            : [new CaptureDocumentTypeSnapshot(session.DocumentTypeId, session.DocumentTypeRowVersion,
                string.Empty, string.Empty, session.WorkflowId, session.WorkflowVersionNumber)];
        var available = (await documentTypes.ListAvailableAsync(session.TenantId, session.RoomId, ct))
            .ToDictionary(item => item.DocumentTypeId);
        var frozen = new Dictionary<Guid, DocumentTypeDefinition>();
        foreach (var snapshot in snapshots)
        {
            if (!available.TryGetValue(snapshot.DocumentTypeId, out var definition) ||
                definition.RowVersion != snapshot.RowVersion)
                throw new CaptureStateException("The capture Document Type snapshot is unavailable.");
            frozen.Add(definition.DocumentTypeId, definition);
        }
        return frozen;
    }

    private static IReadOnlyList<int> SelectAiSourcePageOrdinals(
        CaptureAiProcessingPolicy policy,
        IReadOnlyList<CapturePage> pages,
        IReadOnlyCollection<int>? selectedPageOrdinals)
    {
        var available = pages.OrderBy(page => page.Ordinal).Select(page => page.Ordinal).ToArray();
        return policy.PageSelectionMode switch
        {
            CaptureAiPageSelectionMode.FirstPage => available.Take(1).ToArray(),
            CaptureAiPageSelectionMode.RelevantPages => available.Take(policy.MaximumPagesPerRequest).ToArray(),
            CaptureAiPageSelectionMode.SelectedPages => selectedPageOrdinals!.Distinct().Order().ToArray(),
            CaptureAiPageSelectionMode.EntireDocument => available,
            _ => throw new ArgumentOutOfRangeException()
        };
    }

    private static bool ValidManualDocumentGroups(IEnumerable<int> values)
    {
        var expected = 1;
        var first = true;
        foreach (var value in values)
        {
            if (first)
            {
                if (value != 1) return false;
                first = false;
                continue;
            }
            if (value == expected) continue;
            if (value != expected + 1) return false;
            expected = value;
        }
        return !first;
    }

    private static string BuildSeparatorSheetHtml(CaptureProfile profile, string typeCode, string typeName)
    {
        var payload = string.Join('\n',
            CaptureBatchSplitter.SeparatorToken,
            $"DocumentType={typeCode}",
            $"Profile={profile.Name}");
        var matrix = new MultiFormatWriter().encode(payload, BarcodeFormat.QR_CODE, 360, 360,
            new Dictionary<EncodeHintType, object>
            {
                [EncodeHintType.CHARACTER_SET] = "UTF-8",
                [EncodeHintType.MARGIN] = 2
            });
        var path = new StringBuilder(matrix.Width * matrix.Height / 4);
        for (var y = 0; y < matrix.Height; y++)
            for (var x = 0; x < matrix.Width; x++)
                if (matrix[x, y]) path.Append('M').Append(x).Append(' ').Append(y).Append("h1v1h-1z");
        var safeProfile = WebUtility.HtmlEncode(profile.Name);
        var safeType = WebUtility.HtmlEncode(typeName);
        var safeCode = WebUtility.HtmlEncode(typeCode);
        var safePayload = WebUtility.HtmlEncode(payload);
        return $$$"""
            <!doctype html><html><head><meta charset="utf-8"><title>Contentverse separator - {{{safeProfile}}}</title>
            <style>*{box-sizing:border-box}body{margin:0;font-family:Arial,sans-serif;color:#15151d}.sheet{width:8.5in;min-height:11in;margin:auto;padding:.65in;display:flex;flex-direction:column;align-items:center;text-align:center;border:1px solid #ddd}.brand{font-size:18px;font-weight:700}.eyebrow{margin-top:.35in;font-size:12px;letter-spacing:2px}.title{margin:12px 0 4px;font-size:28px}.subtitle{color:#555;font-size:14px}.qr{width:4.1in;height:4.1in;margin:.35in 0}.facts{width:100%;border-collapse:collapse;text-align:left}.facts th,.facts td{padding:12px;border:1px solid #bbb;font-size:13px}.facts th{width:30%;background:#f5f3ff}.instructions{margin-top:.35in;padding:14px;border:2px dashed #6c4df6;border-radius:8px;font-size:14px}.payload{margin-top:auto;color:#777;font:9px monospace;white-space:pre-wrap}@media print{body{background:#fff}.sheet{border:0;margin:0}}</style></head>
            <body><main class="sheet"><div class="brand">Contentverse Next</div><div class="eyebrow">BATCH CAPTURE CONTROL SHEET</div><h1 class="title">New document separator</h1><p class="subtitle">This page is detected and removed automatically.</p>
            <svg class="qr" viewBox="0 0 {{{matrix.Width}}} {{{matrix.Height}}}" role="img" aria-label="Capture separator QR code"><rect width="100%" height="100%" fill="white"/><path d="{{{path}}}" fill="black"/></svg>
            <table class="facts"><tr><th>Capture profile</th><td>{{{safeProfile}}}</td></tr><tr><th>Document Type</th><td>{{{safeType}}} ({{{safeCode}}})</td></tr></table>
            <div class="instructions"><strong>Place this sheet immediately before the first page of the next document.</strong><br/>Multiple separator sheets may be used in one feeder batch.</div><pre class="payload">{{{safePayload}}}</pre></main><script>window.addEventListener('load',()=>window.print())</script></body></html>
            """;
    }

    private static IReadOnlyDictionary<string, string> ValidateScannerSettings(
        IReadOnlyDictionary<string, string> input)
    {
        var allowed = new HashSet<string>(["deviceId", "dpi", "colorMode", "useFeeder", "duplex"],
            StringComparer.OrdinalIgnoreCase);
        if (input.Keys.Any(key => !allowed.Contains(key)))
            throw new ArgumentException("Only scanner device, DPI, color mode, feeder, and duplex may be overridden.");
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!input.TryGetValue("deviceId", out var deviceId) || string.IsNullOrWhiteSpace(deviceId) ||
            deviceId.Length > 512 || deviceId.Any(char.IsControl))
            throw new ArgumentException("A valid scanner device is required.");
        result["deviceId"] = deviceId.Trim();
        if (input.TryGetValue("dpi", out var dpiValue))
        {
            if (!int.TryParse(dpiValue, out var dpi) || dpi is < 75 or > 1200)
                throw new ArgumentException("Scanner DPI must be between 75 and 1200.");
            result["dpi"] = dpi.ToString();
        }
        if (input.TryGetValue("colorMode", out var colorMode))
        {
            if (colorMode is not ("Color" or "Grayscale" or "BlackAndWhite"))
                throw new ArgumentException("Scanner color mode is invalid.");
            result["colorMode"] = colorMode;
        }
        foreach (var key in new[] { "useFeeder", "duplex" })
        {
            if (!input.TryGetValue(key, out var value)) continue;
            if (!bool.TryParse(value, out var parsed))
                throw new ArgumentException($"Scanner setting '{key}' must be true or false.");
            result[key] = parsed.ToString();
        }
        return result;
    }

    public sealed record SaveCaptureProfileRequest(
        Guid? ProfileId,
        string Name,
        CaptureSourceKind SourceKind,
        Guid RoomId,
        Guid? FolderId,
        Guid DocumentTypeId,
        Guid? WorkflowId,
        string DocumentNamePattern,
        string? DestinationPathPattern,
        IReadOnlyDictionary<string, string?>? DefaultMetadata,
        IReadOnlyDictionary<string, string>? ScannerSettings,
        decimal AutomaticProcessingThreshold = 0.95m,
        bool IsEnabled = true,
        long? ExpectedRowVersion = null);

    public sealed record CreateCaptureSessionRequest(
        Guid? ProfileId,
        SaveCaptureProfileRequest? Configuration = null,
        int? ExpectedPageCount = null,
        string? GroupingMode = null,
        string? SourceFolderName = null,
        string? SourceRelativePath = null,
        bool InteractiveReview = false,
        IReadOnlyDictionary<string, string?>? SourceMetadata = null,
        string? SourceBatchId = null,
        string? ExternalDocumentId = null,
        Guid? ManifestBatchId = null,
        IReadOnlyDictionary<string, string>? ScannerSettings = null);
    public sealed record CreateCaptureManifestDocumentRequest(
        string ExternalDocumentId,
        string DocumentName,
        Guid DocumentTypeId,
        IReadOnlyDictionary<string, string?>? IndexFields,
        IReadOnlyList<string>? FileReferences);
    public sealed record CreateCaptureManifestBatchRequest(
        string ExternalBatchId,
        string SchemaVersion,
        Guid RoomId,
        Guid? DocumentTypeId,
        IReadOnlyList<CreateCaptureManifestDocumentRequest> Documents);
    public sealed record BeginCaptureUploadRequest(int Ordinal, string FileName, string MediaType, long TotalBytes);
    public sealed record ImportRemoteCapturePageRequest(string Uri, string FileName, string MediaType, string? ExpectedSha256 = null);
    public sealed record CompleteInteractiveCaptureSessionRequest(IReadOnlyList<CapturePagePlanItem>? Pages = null);
    public sealed record CaptureAiPreflightRequest(
        int? CandidateOrdinal = null,
        IReadOnlyList<int>? SelectedPageOrdinals = null);
    public sealed record StartCaptureAiJobRequest(
        int CandidateOrdinal,
        CaptureAiCapability Capability,
        IReadOnlyList<int>? SelectedPageOrdinals = null,
        string? Question = null);
    public sealed record ReviewCaptureAiJobRequest(
        CaptureAiReviewDecision Decision,
        IReadOnlyList<string>? AcceptedFieldKeys = null);
    public sealed record CompleteCaptureSessionRequest(int? ExpectedPageCount = null);
    public sealed record ReportCaptureAgentFailureRequest(string? FailureCode, string? FailureMessage);
    public sealed record WatchHeartbeatRequest(string? Error);
    public sealed record CreateWatchedFolderSessionRequest(
        string SourceName,
        string SourceRelativePath,
        string SourceFingerprint,
        int ExpectedPageCount,
        IReadOnlyDictionary<string, string?>? SourceMetadata = null);
    private sealed record WatchedFolderSessionCreated(
        CaptureSession Session, string AgentToken, bool AlreadyExisted, bool UploadRequired);
    public sealed record ResolveCaptureCandidateRequest(
        int CandidateOrdinal,
        Guid? DocumentTypeId,
        IReadOnlyDictionary<string, string?> Metadata);
    public sealed record ResolveCaptureReviewRequest(IReadOnlyList<ResolveCaptureCandidateRequest> Candidates);
}
