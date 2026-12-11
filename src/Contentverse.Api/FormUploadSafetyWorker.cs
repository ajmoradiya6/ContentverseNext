using Contentverse.Modules.Forms;
using Contentverse.Modules.Repository;

namespace Contentverse.Api;

internal sealed record FormUploadSafetyOptions(
    TimeSpan ScanInterval, TimeSpan CleanupInterval, TimeSpan ScanLease,
    int BatchSize);

internal sealed class FormUploadSafetyWorker(
    IServiceScopeFactory scopes, FormUploadSafetyOptions options,
    ILogger<FormUploadSafetyWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (options.ScanInterval < TimeSpan.FromSeconds(5) || options.CleanupInterval < TimeSpan.FromMinutes(1)
            || options.ScanLease < TimeSpan.FromSeconds(30) || options.BatchSize is < 1 or > 100)
            throw new InvalidOperationException("Form upload safety settings are outside their safe range.");
        var nextCleanup = DateTimeOffset.MinValue;
        using var timer = new PeriodicTimer(options.ScanInterval);
        do
        {
            await ScanAsync(stoppingToken);
            if (DateTimeOffset.UtcNow >= nextCleanup)
            {
                await CleanupAsync(stoppingToken);
                nextCleanup = DateTimeOffset.UtcNow.Add(options.CleanupInterval);
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    private async Task ScanAsync(CancellationToken ct)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var repository = scope.ServiceProvider.GetRequiredService<IPublicFormRepository>();
            var store = scope.ServiceProvider.GetRequiredService<IEncryptedObjectStore>();
            var scanner = scope.ServiceProvider.GetRequiredService<IFormMalwareScanner>();
            foreach (var upload in await repository.ClaimUploadsForScanAsync(options.BatchSize, options.ScanLease, ct))
            {
                FormMalwareScanResult result;
                try
                {
                    await using var content = new MemoryStream(checked((int)upload.SizeBytes));
                    await using (var bounded = new BoundedWriteStream(content, upload.SizeBytes, leaveOpen: true))
                    {
                        await store.CopyToAsync(upload.TenantId, new ArtifactStorageLocator(upload.UploadId,
                            upload.TenantId, upload.StorageId, upload.ObjectKey, upload.EncryptionKeyId,
                            upload.MediaType, upload.FileName, upload.SizeBytes, upload.Sha256), bounded, ct);
                    }
                    content.Position = 0;
                    result = await scanner.ScanAsync(upload, content, ct);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (Exception error)
                {
                    result = new(FormMalwareScanVerdict.Unavailable, "ScanProcessingFailed", error.GetType().Name);
                }
                DateTimeOffset? retryAt = result.Verdict == FormMalwareScanVerdict.Unavailable
                    ? DateTimeOffset.UtcNow.AddSeconds(Math.Min(900, Math.Pow(2, Math.Min(upload.Attempt, 9)) * 5))
                    : null;
                try{await repository.CompleteUploadScanAsync(upload.TenantId,upload.UploadId,upload.LeaseId,result,retryAt,ct);}
                catch(FormValidationException error) when(error.Code=="UploadScanLeaseLost")
                {
                    logger.LogInformation("Ignored stale form upload scan completion for {UploadId}.",upload.UploadId);
                    continue;
                }
                if (result.Verdict == FormMalwareScanVerdict.Infected)
                    logger.LogWarning("Rejected malware-positive form upload {UploadId}; code {ScanCode}.", upload.UploadId, result.Code);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception error) { logger.LogError(error, "Form upload malware scan sweep failed."); }
    }

    private async Task CleanupAsync(CancellationToken ct)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var repository = scope.ServiceProvider.GetRequiredService<IPublicFormRepository>();
            var store = scope.ServiceProvider.GetRequiredService<IEncryptedObjectStore>();
            await repository.ExpirePublicFormStateAsync(ct);
            foreach (var package in await repository.ListExpiredUploadPackagesAsync(options.BatchSize, ct))
            {
                foreach (var key in package.ObjectKeys) await store.DeleteAsync(package.TenantId, key, ct);
                await repository.DeleteExpiredUploadAsync(package.TenantId, package.UploadId, ct);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception error) { logger.LogError(error, "Form staging retention cleanup failed."); }
    }
}
