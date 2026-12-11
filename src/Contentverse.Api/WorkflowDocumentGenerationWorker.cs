using System.Text.Json;
using Contentverse.Modules.Forms;
using Contentverse.Modules.Repository;
using Contentverse.Modules.Workflows;

namespace Contentverse.Api;

internal sealed record WorkflowDocumentGenerationOptions(
    string WorkerId, TimeSpan PollInterval, TimeSpan Lease, int BatchSize,
    string ServiceActorUserId);

internal sealed class WorkflowDocumentGenerationWorker(
    IServiceScopeFactory scopes,
    WorkflowDocumentGenerationOptions options,
    ILogger<WorkflowDocumentGenerationWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (options.PollInterval < TimeSpan.FromSeconds(5)
            || options.Lease < TimeSpan.FromSeconds(30) || options.Lease > TimeSpan.FromMinutes(30)
            || options.BatchSize is < 1 or > 100
            || string.IsNullOrWhiteSpace(options.ServiceActorUserId))
            throw new InvalidOperationException(
                "Workflow document generation settings are outside their safe range.");
        using var timer = new PeriodicTimer(options.PollInterval);
        do { await ProcessAsync(stoppingToken); }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    private async Task ProcessAsync(CancellationToken cancellationToken)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var queue = scope.ServiceProvider.GetRequiredService<IWorkflowGenerationJobQueue>();
            var leases = await queue.ClaimAsync(
                options.WorkerId, options.BatchSize, options.Lease, cancellationToken);
            foreach (var lease in leases)
                await ProcessLeaseAsync(scope.ServiceProvider, queue, lease, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception error)
        {
            logger.LogError(error, "Workflow document generation sweep failed.");
        }
    }

    private async Task ProcessLeaseAsync(IServiceProvider services,
        IWorkflowGenerationJobQueue queue, WorkflowGenerationJobLease lease,
        CancellationToken cancellationToken)
    {
        try
        {
            var documents = services.GetRequiredService<IDocumentContentService>();
            if (await documents.FindContentItemAsync(lease.TenantId, lease.DocumentId,
                    lease.WorkflowGenerationJobId, cancellationToken) is { } existingItem)
            {
                var existingGeneratedVersionId = await ResolveGeneratedVersionAsync(
                    documents, lease, cancellationToken);
                await queue.CompleteAsync(lease.TenantId,lease.WorkflowGenerationJobId,options.WorkerId,lease.Attempt,
                    existingItem.ContentItemId, existingGeneratedVersionId,
                    cancellationToken);
                logger.LogInformation(
                    "Reconciled existing generated content item {ContentItemId} for job {JobId}.",
                    lease.WorkflowGenerationJobId, lease.WorkflowGenerationJobId);
                return;
            }
            using var definition = JsonDocument.Parse(lease.DefinitionJson);
            using var answers = JsonDocument.Parse(lease.AnswersJson);
            await using var generated = OpenTemporaryStream();
            var context = new FormPdfRenderContext(
                $"WFG-{lease.WorkflowGenerationJobId:N}", lease.CreatedAt,
                lease.TemplateId.ToString("N"), lease.DefinitionHash, []);
            var processor = services.GetRequiredService<IFormPdfProcessor>();
            if (lease.TemplateObjectId is Guid templateObjectId)
            {
                if (string.IsNullOrWhiteSpace(lease.StorageId)
                    || string.IsNullOrWhiteSpace(lease.ObjectKey)
                    || string.IsNullOrWhiteSpace(lease.EncryptionKeyId)
                    || string.IsNullOrWhiteSpace(lease.TemplateFileName)
                    || lease.TemplateSizeBytes is null
                    || string.IsNullOrWhiteSpace(lease.TemplateSha256))
                    throw new InvalidOperationException("WorkflowTemplateObjectUnavailable");
                await using var template = OpenTemporaryStream();
                await services.GetRequiredService<IEncryptedObjectStore>().CopyToAsync(
                    lease.TenantId, new ArtifactStorageLocator(templateObjectId,
                        lease.TenantId, lease.StorageId, lease.ObjectKey,
                        lease.EncryptionKeyId, "application/pdf", lease.TemplateFileName,
                        lease.TemplateSizeBytes.Value, lease.TemplateSha256), template,
                    cancellationToken);
                template.Position = 0;
                await processor.RenderCompletedAsync(template, definition.RootElement,
                    answers.RootElement, context, generated, cancellationToken);
            }
            else
            {
                await processor.RenderCompletedWebFormAsync(definition.RootElement,
                    answers.RootElement, context, generated, cancellationToken);
            }
            generated.Position = 0;
            await documents.AddContentItemAsync(
                lease.DocumentId, new CreateDocumentContentCommand(
                    lease.TenantId, lease.RoomId, lease.DocumentId, lease.DocumentName,
                    $"Generated by Workflow job {lease.WorkflowGenerationJobId:N}",
                    options.ServiceActorUserId,
                    [new DocumentArtifactUpload(generated, lease.OutputName,
                        "application/pdf", DocumentArtifactType.Original)],
                    ContentItemId: lease.WorkflowGenerationJobId), cancellationToken);
            var generatedVersionId = await ResolveGeneratedVersionAsync(
                documents, lease, cancellationToken);
            await queue.CompleteAsync(lease.TenantId,lease.WorkflowGenerationJobId,options.WorkerId,lease.Attempt,
                lease.WorkflowGenerationJobId, generatedVersionId,
                cancellationToken);
            logger.LogInformation(
                "Generated Workflow document content item {ContentItemId} for job {JobId}.",
                lease.WorkflowGenerationJobId, lease.WorkflowGenerationJobId);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception error)
        {
            var code = error.Message is "WorkflowTemplateObjectUnavailable"
                or "WorkflowGeneratedArtifactProvenanceInvalid"
                ? error.Message : error.GetType().Name;
            await queue.FailAsync(lease.TenantId,lease.WorkflowGenerationJobId,options.WorkerId,lease.Attempt,
                code.Length > 120 ? code[..120] : code, CancellationToken.None);
            logger.Log(lease.Attempt >= lease.MaximumAttempts ? LogLevel.Error : LogLevel.Warning,
                error, "Workflow document generation job {JobId} failed with {Code}.",
                lease.WorkflowGenerationJobId, code);
        }
    }

    private async ValueTask<Guid> ResolveGeneratedVersionAsync(
        IDocumentContentService documents, WorkflowGenerationJobLease lease,
        CancellationToken cancellationToken)
    {
        var versions = await documents.ListContentItemVersionsAsync(
            lease.TenantId, lease.DocumentId, lease.WorkflowGenerationJobId,
            0, 100, cancellationToken);
        var expectedComment = $"Generated by Workflow job {lease.WorkflowGenerationJobId:N}";
        var generated = versions.Items.SingleOrDefault(value =>
            value.VersionNumber == 1
            && string.Equals(value.CreatedBy, options.ServiceActorUserId,
                StringComparison.Ordinal)
            && string.Equals(value.Comment, expectedComment,
                StringComparison.Ordinal));
        return generated?.ContentItemVersionId
            ?? throw new InvalidOperationException(
                "WorkflowGeneratedArtifactProvenanceInvalid");
    }

    private static FileStream OpenTemporaryStream() => new(Path.Combine(Path.GetTempPath(),
        $"contentverse-workflow-generation-{Guid.NewGuid():N}.tmp"), FileMode.CreateNew,
        FileAccess.ReadWrite, FileShare.None, 1024 * 128,
        FileOptions.Asynchronous | FileOptions.SequentialScan | FileOptions.DeleteOnClose);
}
