using Contentverse.Modules.Audit;
using Contentverse.Modules.Capture;
using Contentverse.Modules.Repository;
using Microsoft.Extensions.Options;

namespace Contentverse.Worker.BatchScanning;

public sealed class CaptureStagingCleanupOptions
{
    public bool Enabled { get; set; } = true;
    public int SweepIntervalMinutes { get; set; } = 5;
    public int CompletedRetentionHours { get; set; } = 24;
    public int FailedRetentionDays { get; set; } = 7;
    public int LeaseMinutes { get; set; } = 30;
    public int BatchSize { get; set; } = 25;
}

public sealed class CaptureStagingCleanupWorker(
    IServiceScopeFactory scopeFactory,
    IOptions<CaptureStagingCleanupOptions> options,
    ILogger<CaptureStagingCleanupWorker> logger) : BackgroundService
{
    private readonly CaptureStagingCleanupOptions _options = options.Value;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_options.Enabled)
        {
            logger.LogInformation("Capture staging cleanup is disabled.");
            return;
        }
        ValidateOptions();
        logger.LogInformation(
            "Capture staging cleanup started: completed retention {CompletedHours}h, failed/expired retention {FailedDays}d.",
            _options.CompletedRetentionHours, _options.FailedRetentionDays);
        while (!stoppingToken.IsCancellationRequested)
        {
            try { await SweepAsync(stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception exception) { logger.LogError("Capture staging cleanup sweep failed with {ErrorType}.", exception.GetType().Name); }
            await Task.Delay(TimeSpan.FromMinutes(_options.SweepIntervalMinutes), stoppingToken);
        }
    }

    internal async ValueTask SweepAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<CaptureStagingCleanupProcessor>()
            .SweepAsync(_options, cancellationToken);
    }

    private void ValidateOptions()
    {
        if (_options.SweepIntervalMinutes is < 1 or > 1440)
            throw new InvalidOperationException("Capture staging cleanup interval must be between 1 and 1,440 minutes.");
        if (_options.CompletedRetentionHours is < 1 or > 8760)
            throw new InvalidOperationException("Completed capture staging retention must be between 1 and 8,760 hours.");
        if (_options.FailedRetentionDays is < 1 or > 3650)
            throw new InvalidOperationException("Failed capture staging retention must be between 1 and 3,650 days.");
        if (_options.LeaseMinutes is < 1 or > 1440)
            throw new InvalidOperationException("Capture staging cleanup lease must be between 1 and 1,440 minutes.");
        if (_options.BatchSize is < 1 or > 500)
            throw new InvalidOperationException("Capture staging cleanup batch size must be between 1 and 500.");
    }
}

public sealed class CaptureStagingCleanupProcessor(
    ICaptureStagingCleanupRepository repository,
    IEncryptedObjectStore objectStore,
    IAuditTrail audit,
    ILogger<CaptureStagingCleanupProcessor> logger)
{
    public async ValueTask SweepAsync(
        CaptureStagingCleanupOptions options, CancellationToken cancellationToken = default)
    {
        var now = DateTimeOffset.UtcNow;
        var sweep = await repository.ClaimStagingCleanupAsync(now,
            TimeSpan.FromHours(options.CompletedRetentionHours),
            TimeSpan.FromDays(options.FailedRetentionDays),
            TimeSpan.FromMinutes(options.LeaseMinutes), options.BatchSize, cancellationToken);
        foreach (var expired in sweep.ExpiredSessions)
            await TryAuditAsync(new AuditEvent(Guid.NewGuid(), expired.TenantId, null,
                AuditAction.CaptureSessionExpired, "CaptureSession", expired.SessionId.ToString(), true, null,
                new Dictionary<string, string>
                {
                    ["initiatedBy"] = expired.InitiatedBy,
                    ["pageCount"] = expired.PageCount.ToString(),
                    ["stagingBytes"] = expired.TotalBytes.ToString()
                }, now), "expiry", expired.SessionId, cancellationToken);

        foreach (var claim in sweep.Claims)
        {
            try
            {
                foreach (var page in claim.Pages)
                {
                    if (!page.StorageId.Equals(objectStore.StorageId, StringComparison.Ordinal))
                        throw new InvalidOperationException(
                            $"Capture staging object belongs to storage '{page.StorageId}', but this worker owns '{objectStore.StorageId}'.");
                    await objectStore.DeleteAsync(claim.TenantId, page.ObjectKey, cancellationToken);
                }
                foreach (var chunk in claim.UploadChunks ?? [])
                {
                    if (!chunk.StorageId.Equals(objectStore.StorageId, StringComparison.Ordinal))
                        throw new InvalidOperationException(
                            $"Capture upload chunk belongs to storage '{chunk.StorageId}', but this worker owns '{objectStore.StorageId}'.");
                    await objectStore.DeleteAsync(claim.TenantId, chunk.ObjectKey, cancellationToken);
                }
                foreach (var artifact in claim.ProcessingArtifacts ?? [])
                {
                    if (!artifact.StorageId.Equals(objectStore.StorageId, StringComparison.Ordinal))
                        throw new InvalidOperationException(
                            $"Capture processing artifact belongs to storage '{artifact.StorageId}', but this worker owns '{objectStore.StorageId}'.");
                    await objectStore.DeleteAsync(claim.TenantId, artifact.ObjectKey, cancellationToken);
                }
                if (!await repository.CompleteStagingCleanupAsync(
                        claim.TenantId, claim.SessionId, claim.ClaimId, DateTimeOffset.UtcNow, cancellationToken))
                    throw new InvalidOperationException("Capture staging cleanup lease was lost before completion.");
                await TryAuditAsync(new AuditEvent(Guid.NewGuid(), claim.TenantId, null,
                    AuditAction.CaptureStagingCleaned, "CaptureSession", claim.SessionId.ToString(), true, null,
                    new Dictionary<string, string>
                    {
                        ["initiatedBy"] = claim.InitiatedBy,
                        ["terminalStatus"] = claim.SessionStatus.ToString(),
                        ["objectCount"] = (claim.Pages.Count + (claim.UploadChunks?.Count ?? 0) +
                            (claim.ProcessingArtifacts?.Count ?? 0)).ToString(),
                        ["stagingBytes"] = (claim.Pages.Sum(page => page.CiphertextSizeBytes) +
                            (claim.UploadChunks?.Sum(chunk => chunk.CiphertextSizeBytes) ?? 0) +
                            (claim.ProcessingArtifacts?.Sum(artifact => artifact.CiphertextSizeBytes) ?? 0)).ToString(),
                        ["attempt"] = claim.Attempt.ToString()
                    }, DateTimeOffset.UtcNow), "cleanup", claim.SessionId, cancellationToken);
                logger.LogInformation("Deleted {ObjectCount} capture staging objects for session {SessionId}.",
                    claim.Pages.Count + (claim.UploadChunks?.Count ?? 0) +
                    (claim.ProcessingArtifacts?.Count ?? 0), claim.SessionId);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch (Exception exception)
            {
                await repository.FailStagingCleanupAsync(claim.TenantId, claim.SessionId, claim.ClaimId,
                    "Capture staging cleanup failed.", CancellationToken.None);
                logger.LogError("Capture staging cleanup failed for session {SessionId} on attempt {Attempt} with {ErrorType}.",
                    claim.SessionId, claim.Attempt, exception.GetType().Name);
            }
        }
    }

    private async ValueTask TryAuditAsync(
        AuditEvent auditEvent, string operation, Guid sessionId, CancellationToken cancellationToken)
    {
        try { await audit.AppendAsync(auditEvent, cancellationToken); }
        catch (Exception exception)
        {
            logger.LogError("Could not append capture staging {Operation} audit for session {SessionId}; {ErrorType}.",
                operation, sessionId, exception.GetType().Name);
        }
    }
}
