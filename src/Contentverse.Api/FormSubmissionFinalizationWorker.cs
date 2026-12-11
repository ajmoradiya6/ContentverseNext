using Contentverse.Modules.DocumentTypes;
using Contentverse.Modules.Forms;
using Contentverse.Modules.Repository;
using Contentverse.Modules.Workflows;

namespace Contentverse.Api;

internal sealed record FormFinalizationOptions(
    TimeSpan PollInterval, TimeSpan Lease, int BatchSize,
    int MaximumAttempts, string ServiceActorUserId);

internal sealed class FormSubmissionFinalizationWorker(
    IServiceScopeFactory scopes, FormFinalizationOptions options,
    ILogger<FormSubmissionFinalizationWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (options.PollInterval < TimeSpan.FromSeconds(5) || options.Lease < TimeSpan.FromMinutes(1) || options.Lease>TimeSpan.FromHours(4)||
            options.BatchSize is < 1 or > 20 || options.MaximumAttempts is < 1 or > 50 ||
            string.IsNullOrWhiteSpace(options.ServiceActorUserId))
            throw new InvalidOperationException("Form finalization settings are outside their safe range.");
        using var timer = new PeriodicTimer(options.PollInterval);
        do { await SweepAsync(stoppingToken); }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    private async Task SweepAsync(CancellationToken cancellationToken)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var repository = scope.ServiceProvider.GetRequiredService<IPublicFormRepository>();
            foreach (var submission in await repository.ClaimFinalizationsAsync(options.BatchSize,options.Lease,
                         options.MaximumAttempts,options.ServiceActorUserId,cancellationToken))
                await FinalizeAsync(scope.ServiceProvider, submission, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception error) { logger.LogError(error, "Form submission finalization sweep failed."); }
    }

    private async Task FinalizeAsync(IServiceProvider services, FormFinalizationLease submission, CancellationToken ct)
    {
        var repository = services.GetRequiredService<IPublicFormRepository>();
        try
        {
            var documents = services.GetRequiredService<IDocumentRepository>();
            var existing = await documents.FindByIdAsync(submission.TenantId, submission.SubmissionId, ct);
            if (existing?.CurrentVersionId is Guid existingVersion)
            {
                await StartWorkflowAsync(services, submission, existing, ct);
                await DeleteStagingAsync(services, submission, ct);
                await repository.CompleteFinalizationAsync(new(submission.TenantId,submission.SubmissionId,
                    submission.LeaseId,existing.DocumentId,existingVersion,existing.FolderId,options.ServiceActorUserId),ct);
                return;
            }

            var documentTypes = services.GetRequiredService<IDocumentTypeRepository>();
            var documentType = await documentTypes.FindAsync(submission.TenantId, submission.DocumentTypeId, ct)
                ?? throw new FormValidationException("DocumentTypeUnavailable", "The published Document Type is unavailable.");
            if (!AvailableInRoom(documentType, submission.RoomId))
                throw new FormValidationException("DocumentTypeRoomMismatch", "The Document Type is no longer available in the destination room.");
            var autoFields = documentType.Fields.Where(field => !field.IsRetired &&
                field.FieldType == DocumentMetadataFieldType.AutoSequence).Select(field => field.FieldId).ToArray();
            var sequences = await repository.ReserveAutoSequencesAsync(submission.TenantId,
                documentType.DocumentTypeId, autoFields, ct);
            var plan = FormSubmissionFinalizationPolicy.Resolve(submission, documentType, sequences);
            if (submission.WorkflowId is Guid selectedWorkflowId)
            {
                var assignment = (await services.GetRequiredService<IWorkflowRepository>()
                    .ListDocumentTypeAssignmentsAsync(submission.TenantId, documentType.DocumentTypeId, ct))
                    .SingleOrDefault(item => item.WorkflowId == selectedWorkflowId &&
                        item.WorkflowVersionNumber == submission.WorkflowVersion);
                if (assignment is null)
                    throw new FormValidationException("WorkflowIncompatible",
                        "The published workflow version is no longer assigned to the Document Type.");
            }

            var workspace = services.GetRequiredService<IRepositoryWorkspaceRepository>();
            if (submission.BaseFolderId is Guid baseFolder &&
                await workspace.FindFolderAsync(submission.TenantId, submission.RoomId, baseFolder, ct) is not { Status: "Active" })
                throw new FormValidationException("BaseFolderUnavailable", "The configured base folder is unavailable.");
            var destination = await workspace.FindOrCreateFolderPathAsync(new(
                submission.TenantId, submission.RoomId, submission.BaseFolderId,
                plan.DestinationSegments, options.ServiceActorUserId), ct);

            var streams = new List<Stream>();
            try
            {
                var artifacts = new List<DocumentArtifactUpload>();
                var pdf = OpenTemporaryStream(); streams.Add(pdf);
                await RenderPdfAsync(services, submission, plan, pdf, streams, ct);
                pdf.Position = 0;
                artifacts.Add(new(pdf, "Completed Form.pdf", "application/pdf", DocumentArtifactType.Original, Ordinal: 0));
                var store = services.GetRequiredService<IEncryptedObjectStore>();
                var ordinal = 1;
                foreach (var upload in FormSubmissionFinalizationPolicy.OrderUploads(submission.Definition, submission.Uploads))
                {
                    var content = OpenTemporaryStream(); streams.Add(content);
                    await store.CopyToAsync(submission.TenantId, UploadLocator(submission.TenantId, upload), content, ct);
                    content.Position = 0;
                    artifacts.Add(new(content, Path.GetFileName(upload.FileName), upload.MediaType,
                        DocumentArtifactType.Original, Ordinal: ordinal++));
                }
                if (documentType.MaximumDocumentSizeBytes is long maximum &&
                    artifacts.Sum(item => item.Content.Length) > maximum)
                    throw new FormValidationException("DocumentSizeLimitExceeded", "The completed form package exceeds the Document Type size limit.");

                var service = services.GetRequiredService<IDocumentContentService>();
                var workflow = submission.WorkflowId is Guid workflowId && submission.WorkflowVersion is int workflowVersion
                    ? new CommitDocumentWorkflowSelection(workflowId, workflowVersion) : null;
                var manifest = await service.CreateAsync(new(submission.TenantId, submission.RoomId,
                    submission.SubmissionId, plan.DocumentName, $"External form submission {plan.SubmissionReference}",
                    options.ServiceActorUserId, artifacts, destination?.FolderId,
                    Classification: plan.Classification, WorkflowSelection: workflow), ct);
                await StartWorkflowAsync(services, submission, manifest.Document, ct);
                await DeleteStagingAsync(services, submission, ct);
                await repository.CompleteFinalizationAsync(new(submission.TenantId,submission.SubmissionId,
                    submission.LeaseId,manifest.Document.DocumentId,manifest.Version.VersionId,destination?.FolderId,
                    options.ServiceActorUserId),ct);
                logger.LogInformation("Finalized form submission {SubmissionId} as document {DocumentId}.",
                    submission.SubmissionId, manifest.Document.DocumentId);
            }
            finally
            {
                foreach (var stream in streams) await stream.DisposeAsync();
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch(FormValidationException error) when(error.Code=="FinalizationLeaseLost")
        {
            logger.LogInformation("Ignored stale form finalization completion for {SubmissionId}.",submission.SubmissionId);
        }
        catch (Exception error)
        {
            var terminal = error is FormValidationException or DocumentMetadataValidationException or ArgumentException ||
                submission.Attempt >= options.MaximumAttempts;
            var code = error switch
            {
                FormValidationException validation => validation.Code,
                DocumentMetadataValidationException => "DocumentMetadataInvalid",
                _ => error.GetType().Name
            };
            DateTimeOffset? retryAt = terminal ? null : DateTimeOffset.UtcNow.AddSeconds(
                Math.Min(3600, Math.Pow(2, Math.Min(submission.Attempt, 10)) * 10));
            await repository.FailFinalizationAsync(new(submission.TenantId,submission.SubmissionId,submission.LeaseId,
                code,retryAt,terminal,options.ServiceActorUserId),CancellationToken.None);
            logger.Log(terminal ? LogLevel.Error : LogLevel.Warning, error,
                "Form submission {SubmissionId} finalization failed with {Code}; terminal={Terminal}.",
                submission.SubmissionId, code, terminal);
        }
    }

    private static async Task RenderPdfAsync(IServiceProvider services, FormFinalizationLease submission,
        FormSubmissionFinalizationPlan plan, Stream destination, ICollection<Stream> streams, CancellationToken ct)
    {
        var processor = services.GetRequiredService<IFormPdfProcessor>();
        var brand = await LoadPdfBrandAsync(services, submission, ct);
        var form = await services.GetRequiredService<IFormRepository>().FindAsync(submission.TenantId, submission.FormId, ct);
        var filesByField = submission.Uploads.GroupBy(item => item.FieldKey, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key,
                group => (IReadOnlyList<string>)group.Select(item => Path.GetFileName(item.FileName)).ToArray(),
                StringComparer.OrdinalIgnoreCase);
        var context = new FormPdfRenderContext(plan.SubmissionReference, submission.SubmittedAt,
            submission.FormVersionNumber.ToString(), submission.DefinitionHash,
            submission.Uploads.Select(item => Path.GetFileName(item.FileName)).ToArray(), brand, filesByField,
            form?.Description);
        if (submission.PdfTemplate is null)
        {
            if (submission.Definition.TryGetProperty("pdfLayout", out var layout) && layout.ValueKind == System.Text.Json.JsonValueKind.Object)
                throw new FormValidationException("PdfTemplateUnavailable", "The published PDF template is unavailable.");
            await processor.RenderCompletedWebFormAsync(submission.Definition, submission.Answers, context, destination, ct);
            return;
        }
        var template = OpenTemporaryStream(); streams.Add(template);
        var store = services.GetRequiredService<IEncryptedObjectStore>();
        var value = submission.PdfTemplate;
        await store.CopyToAsync(submission.TenantId, new(value.ObjectId, value.TenantId, value.StorageId,
            value.ObjectKey, value.EncryptionKeyId, value.MediaType, value.OriginalFileName,
            value.PlaintextSizeBytes, value.PlaintextSha256), template, ct);
        template.Position = 0;
        await processor.RenderCompletedAsync(template, submission.Definition, submission.Answers, context, destination, ct);
    }

    private static async ValueTask<FormPdfBrand?> LoadPdfBrandAsync(IServiceProvider services,
        FormFinalizationLease submission, CancellationToken ct)
    {
        var branding = services.GetRequiredService<IFormBrandingRepository>();
        var profile=await branding.FindPublishedAsync(submission.TenantId,submission.PublicationId,ct);
        if (profile is null) return null;
        byte[]? logoBytes = null;
        string? logoMediaType = null;
        if(profile.HasLogo&&await branding.FindPublishedLogoAsync(submission.TenantId,submission.PublicationId,ct) is { } logo)
        {
            await using var content = new MemoryStream(checked((int)logo.PlaintextSizeBytes));
            await services.GetRequiredService<IEncryptedObjectStore>().CopyToAsync(submission.TenantId,
                new ArtifactStorageLocator(logo.ObjectId, logo.TenantId, logo.StorageId, logo.ObjectKey,
                    logo.EncryptionKeyId, logo.MediaType, logo.OriginalFileName,
                    logo.PlaintextSizeBytes, logo.PlaintextSha256), content, ct);
            logoBytes = content.ToArray();
            logoMediaType = logo.MediaType;
        }
        return new(profile.OrganizationName, profile.PrimaryColor, profile.PrimaryForeground,
            profile.SupportText, profile.SupportUrl, logoBytes, logoMediaType);
    }

    private static async Task StartWorkflowAsync(IServiceProvider services, FormFinalizationLease submission,
        DocumentRecord document, CancellationToken ct)
    {
        if (submission.WorkflowId is null) return;
        var workflows = services.GetRequiredService<IWorkflowRuntimeRepository>();
        var command = new StartDocumentWorkflowCommand(submission.TenantId, submission.RoomId,
            document.DocumentId, document.Name, submission.DocumentTypeId,
            services.GetRequiredService<FormFinalizationOptions>().ServiceActorUserId,
            WorkflowStartSource.DocumentCreated);
        await workflows.QueueDocumentCreatedStartAsync(command, ct);
        try { await workflows.StartForDocumentAsync(command, ct); }
        catch (Exception) { /* The durable start request owns retries. */ }
    }

    private static async Task DeleteStagingAsync(IServiceProvider services, FormFinalizationLease submission, CancellationToken ct)
    {
        var store = services.GetRequiredService<IEncryptedObjectStore>();
        foreach (var upload in submission.Uploads)
            await store.DeleteAsync(submission.TenantId, upload.ObjectKey, ct);
    }

    private static ArtifactStorageLocator UploadLocator(string tenantId, FormFinalizationUpload value) => new(
        value.UploadId, tenantId, value.StorageId, value.ObjectKey, value.EncryptionKeyId,
        value.MediaType, value.FileName, value.SizeBytes, value.Sha256);

    private static FileStream OpenTemporaryStream() => new(Path.Combine(Path.GetTempPath(),
        $"contentverse-form-{Guid.NewGuid():N}.tmp"), FileMode.CreateNew, FileAccess.ReadWrite,
        FileShare.None, 1024 * 128, FileOptions.Asynchronous | FileOptions.SequentialScan | FileOptions.DeleteOnClose);

    private static bool AvailableInRoom(DocumentTypeDefinition value, Guid roomId) => value.RoomScope switch
    {
        DocumentTypeRoomScope.AllRooms => true,
        DocumentTypeRoomScope.SelectedRooms => value.RoomIds.Contains(roomId),
        _ => false
    };
}
