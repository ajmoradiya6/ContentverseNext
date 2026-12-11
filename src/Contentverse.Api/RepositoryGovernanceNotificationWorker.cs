using Contentverse.Modules.Notifications;
using Contentverse.Modules.Repository;

namespace Contentverse.Api;

internal sealed record RepositoryGovernanceNotificationOptions(bool Enabled, TimeSpan SweepInterval);

internal sealed class RepositoryGovernanceNotificationWorker(
    IServiceScopeFactory scopeFactory,
    RepositoryGovernanceNotificationOptions options,
    ILogger<RepositoryGovernanceNotificationWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Enabled)
        {
            logger.LogInformation("Repository governance notifications are disabled.");
            return;
        }
        if (options.SweepInterval < TimeSpan.FromMinutes(1))
            throw new InvalidOperationException("Repository governance notification interval must be at least one minute.");
        await SweepAsync(stoppingToken);
        using var timer = new PeriodicTimer(options.SweepInterval);
        while (await timer.WaitForNextTickAsync(stoppingToken)) await SweepAsync(stoppingToken);
    }

    private async Task SweepAsync(CancellationToken cancellationToken)
    {
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var governance = scope.ServiceProvider.GetRequiredService<IRepositoryAccessGovernanceRepository>();
            var certifications = scope.ServiceProvider.GetRequiredService<IRepositoryAccessCertificationRepository>();
            var risks = scope.ServiceProvider.GetRequiredService<IRepositoryAccessRiskRepository>();
            var delegations = scope.ServiceProvider.GetRequiredService<IRepositoryApprovalDelegationRepository>();
            var publisher = scope.ServiceProvider.GetRequiredService<IUserNotificationPublisher>();
            var generatedCampaigns = await certifications.GenerateDueCampaignsAsync(cancellationToken);
            if (generatedCampaigns > 0)
                logger.LogInformation("Generated {CertificationCampaignCount} recurring access certification campaigns.", generatedCampaigns);
            var riskCount = await risks.ScanAllAsync(cancellationToken);
            if (riskCount > 0)
                logger.LogInformation("Refreshed {RepositoryAccessRiskCount} repository access risk detections.", riskCount);
            var candidates = await governance.ListNotificationCandidatesAsync(cancellationToken);
            foreach (var group in candidates.GroupBy(value => (value.TenantId, value.Stage, value.EntityType, value.EntityId)))
            {
                var candidate = group.First();
                var recipients = candidate.RouteToGovernanceReviewers
                    ? group.Select(value => value.RecipientUserId).Distinct().ToArray()
                    : candidate.RoomId is Guid roomId
                        ? await delegations.ListApproverUserIdsAsync(candidate.TenantId, roomId, candidate.FolderId, cancellationToken)
                        : [candidate.RecipientUserId];
                foreach (var recipient in recipients)
                    await publisher.PublishAsync(new(
                        candidate.TenantId, recipient.ToString(), candidate.RoomId,
                        $"repository.governance.{candidate.Stage.ToLowerInvariant()}", candidate.EntityType,
                        candidate.EntityId.ToString(), candidate.Urgent ? UserNotificationSeverity.Urgent : UserNotificationSeverity.Attention,
                        candidate.Title, candidate.Message, candidate.ActionUrl, true,
                        $"repository-governance:{candidate.Stage}:{candidate.EntityId}"), cancellationToken);
            }
            if (candidates.Count > 0)
                logger.LogInformation("Processed {GovernanceNotificationCount} repository governance notification candidates.", candidates.Count);
            var certificationCandidates = await certifications.SweepAsync(cancellationToken);
            foreach (var candidate in certificationCandidates)
                foreach (var recipient in candidate.ReviewerUserIds.Count > 0
                             ? candidate.ReviewerUserIds
                             : await delegations.ListApproverUserIdsAsync(candidate.TenantId, candidate.RoomId, candidate.FolderId, cancellationToken))
                    await publisher.PublishAsync(new(
                        candidate.TenantId, recipient.ToString(), candidate.RoomId,
                        $"repository.access-certification.{candidate.Stage.ToLowerInvariant()}",
                        "RepositoryAccessCertification", candidate.CampaignId.ToString(),
                        candidate.Urgent ? UserNotificationSeverity.Urgent : UserNotificationSeverity.Attention,
                        candidate.Title, candidate.Message, "/access-approvals", true,
                        $"repository-certification:{candidate.Stage}:{candidate.CampaignId}"), cancellationToken);
            if (certificationCandidates.Count > 0)
                logger.LogInformation("Processed {CertificationNotificationCount} access certification notification candidates.", certificationCandidates.Count);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception exception)
        {
            logger.LogError("Repository governance notification sweep failed with {ErrorType}.",
                exception.GetType().Name);
        }
    }
}
