using Contentverse.Modules.Forms;
using Contentverse.Modules.Repository;
using Contentverse.Modules.Workflows;

namespace Contentverse.Api;

internal sealed record WorkflowEvidenceSafetyOptions(
    string WorkerId, TimeSpan PollInterval, TimeSpan Lease, int BatchSize);

internal sealed class WorkflowEvidenceSafetyWorker(
    IServiceScopeFactory scopes,
    WorkflowEvidenceSafetyOptions options,
    ILogger<WorkflowEvidenceSafetyWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (options.PollInterval < TimeSpan.FromSeconds(5)
            || options.Lease < TimeSpan.FromSeconds(30) || options.Lease > TimeSpan.FromMinutes(30)
            || options.BatchSize is < 1 or > 100)
            throw new InvalidOperationException(
                "Workflow evidence safety settings are outside their safe range.");
        using var timer = new PeriodicTimer(options.PollInterval);
        do { await ProcessAsync(stoppingToken); }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    private async Task ProcessAsync(CancellationToken cancellationToken)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var workflows = scope.ServiceProvider.GetRequiredService<IUnifiedDocumentWorkflowRepository>();
            var documents = scope.ServiceProvider.GetRequiredService<IDocumentContentService>();
            var scanner = scope.ServiceProvider.GetRequiredService<IFormMalwareScanner>();
            var analyzer = scope.ServiceProvider.GetRequiredService<IWorkflowEvidenceAnalyzer>();
            var leases = await workflows.ClaimEvidenceProcessingAsync(
                options.WorkerId, options.BatchSize, options.Lease, cancellationToken);
            foreach (var lease in leases)
            {
                using var processing = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                var renewal = RenewLeaseUntilCompletedAsync(workflows, lease, processing,
                    cancellationToken);
                var state = WorkflowEvidenceMalwareScanState.Unavailable;
                var results = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                IReadOnlyDictionary<string, string> proposedFields =
                    new Dictionary<string, string>();
                try
                {
                    var artifact = await documents.FindArtifactAsync(
                        lease.TenantId, lease.DocumentId, lease.ArtifactId, processing.Token)
                        ?? throw new InvalidOperationException("EvidenceArtifactUnavailable");
                    await using var content = lease.SizeBytes <= 25L * 1024 * 1024
                        ? new MemoryStream(checked((int)lease.SizeBytes)) : new MemoryStream();
                    await using (var bounded = new BoundedWriteStream(content, lease.SizeBytes, leaveOpen: true))
                    {
                        await documents.CopyArtifactToAsync(artifact, bounded, processing.Token);
                    }
                    content.Position = 0;
                    var scan = await scanner.ScanAsync(new(
                        lease.EvidenceFileId, lease.TenantId, lease.EvidenceRequirementId,
                        lease.FileName, lease.MediaType, artifact.StorageId, artifact.ObjectKey,
                        artifact.EncryptionKeyId, lease.SizeBytes, lease.PlaintextSha256,
                        lease.EvidenceProcessingJobId, lease.Attempt), content, processing.Token);
                    state = scan.Verdict switch
                    {
                        FormMalwareScanVerdict.Clean => WorkflowEvidenceMalwareScanState.Passed,
                        FormMalwareScanVerdict.Infected => WorkflowEvidenceMalwareScanState.Failed,
                        _ => WorkflowEvidenceMalwareScanState.Unavailable
                    };
                    if (!string.IsNullOrWhiteSpace(scan.Code)) results["malware.code"] = scan.Code;
                    if (!string.IsNullOrWhiteSpace(scan.Detail)) results["malware.detail"] = scan.Detail;
                    if (scan.Verdict == FormMalwareScanVerdict.Clean)
                    {
                        content.Position = 0;
                        var analysis = await analyzer.AnalyzeAsync(lease, content, processing.Token);
                        foreach (var result in analysis.Results) results[result.Key] = result.Value;
                        proposedFields = analysis.ProposedFields;
                        if (!results.ContainsKey("validation.status"))
                            results["validation.status"] = analysis.Available && !analysis.RequiresReview
                                ? "Passed" : "NeedsReview";
                        else if (analysis.RequiresReview)
                            results["validation.status"] = "NeedsReview";
                    }
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    await processing.CancelAsync();
                    await renewal;
                    throw;
                }
                catch (OperationCanceledException) when (processing.IsCancellationRequested)
                {
                    logger.LogInformation(
                        "Evidence processing claim {EvidenceProcessingJobId} was lost during attempt {Attempt}; stale results were discarded.",
                        lease.EvidenceProcessingJobId, lease.Attempt);
                }
                catch (Exception error)
                {
                    state = WorkflowEvidenceMalwareScanState.Unavailable;
                    results["malware.code"] = "EvidenceScanProcessingFailed";
                    results["malware.detail"] = error.GetType().Name;
                }
                results["malware.attempt"] = lease.Attempt.ToString();
                results["malware.maximumAttempts"] = lease.MaximumAttempts.ToString();
                var stillOwned = !processing.IsCancellationRequested;
                await processing.CancelAsync();
                await renewal;
                if (!stillOwned) continue;
                try
                {
                    await workflows.RecordEvidenceProcessingAsync(new(
                        lease.TenantId, lease.DocumentId, lease.EvidenceRequirementId,
                        lease.EvidenceFileId, state, results, proposedFields,
                        lease.EvidenceRowVersion, $"worker:{options.WorkerId}",
                        LeaseOwner:options.WorkerId,LeaseAttempt:lease.Attempt),cancellationToken);
                }
                catch (UnifiedDocumentWorkflowConcurrencyException)
                {
                    logger.LogInformation(
                        "Evidence file {EvidenceFileId} changed while scan attempt {Attempt} was running; the queue will reconcile on a later claim.",
                        lease.EvidenceFileId, lease.Attempt);
                }
                if (state == WorkflowEvidenceMalwareScanState.Failed)
                    logger.LogWarning("Rejected malware-positive workflow evidence file {EvidenceFileId}.",
                        lease.EvidenceFileId);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception error)
        {
            logger.LogError(error, "Workflow evidence safety sweep failed.");
        }
    }

    private async Task RenewLeaseUntilCompletedAsync(
        IUnifiedDocumentWorkflowRepository workflows, WorkflowEvidenceProcessingLease lease,
        CancellationTokenSource processing, CancellationToken stoppingToken)
    {
        var interval = TimeSpan.FromTicks(Math.Max(TimeSpan.FromSeconds(10).Ticks,
            Math.Min(TimeSpan.FromMinutes(1).Ticks, options.Lease.Ticks / 3)));
        try
        {
            while (!processing.IsCancellationRequested)
            {
                await Task.Delay(interval, processing.Token);
                if (!await workflows.RenewEvidenceProcessingLeaseAsync(
                        lease.EvidenceProcessingJobId, lease.TenantId, options.WorkerId,
                        lease.Attempt, options.Lease, processing.Token))
                {
                    await processing.CancelAsync();
                    return;
                }
            }
        }
        catch (OperationCanceledException) when (processing.IsCancellationRequested
            || stoppingToken.IsCancellationRequested)
        {
            // Normal completion, host shutdown, or lease loss stops the heartbeat.
        }
        catch (Exception error)
        {
            logger.LogWarning(error,
                "Evidence processing lease renewal failed for claim {EvidenceProcessingJobId}; in-flight results will be discarded.",
                lease.EvidenceProcessingJobId);
            await processing.CancelAsync();
        }
    }
}
