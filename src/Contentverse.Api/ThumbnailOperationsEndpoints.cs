using Contentverse.Contracts.Jobs;
using Contentverse.Contracts.Queues;
using Contentverse.Modules.Audit;
using Contentverse.Modules.Identity;
using Contentverse.Modules.Repository;
using Contentverse.Modules.Tenancy;

namespace Contentverse.Api;

internal static class ThumbnailOperationsEndpoints
{
    public static void MapThumbnailOperationsEndpoints(this WebApplication app, IConfiguration configuration)
    {
        var group = app.MapGroup("/admin/thumbnail-operations")
            .RequireAuthorizationIfKeycloak(configuration);

        group.MapGet("/health", async (ITenantContextAccessor tenant, IIdentityResolver identity,
            IThumbnailOperationsRepository operations, CancellationToken ct) =>
        {
            var admin = await SaasAdministrationEndpoints.ResolveTenantAdminAsync(tenant, identity, ct);
            if (admin.User is null) return admin.Error!;
            return Results.Ok(await operations.GetHealthAsync(
                tenant.Current.TenantId, ThumbnailGenerationJob.CurrentProfile, ct));
        });

        group.MapPost("/backfill", async (ThumbnailBackfillRequest request,
            ITenantContextAccessor tenant, IIdentityResolver identity,
            IThumbnailOperationsRepository operations, IDocumentJobQueue queue,
            IAuditTrail audit, CancellationToken ct) =>
        {
            var admin = await SaasAdministrationEndpoints.ResolveTenantAdminAsync(tenant, identity, ct);
            if (admin.User is null) return admin.Error!;
            var limit = Math.Clamp(request.Limit ?? 200, 1, 1000);
            var candidates = await operations.ListBackfillCandidatesAsync(
                tenant.Current.TenantId, ThumbnailGenerationJob.CurrentProfile, limit, ct);
            foreach (var item in candidates)
            {
                var targetObjectId = ThumbnailGenerationJob.TargetObjectId(item.ContentItemVersionId);
                var targetObjectKey = DocumentObjectKey.Create(
                    tenant.Current.TenantId, item.DocumentId, item.DocumentVersionId, targetObjectId);
                await queue.EnqueueAsync(ThumbnailGenerationJob.Create(
                    tenant.Current.TenantId, admin.User.UserId, item.DocumentId, item.ContentItemId,
                    item.ContentItemVersionId, item.DocumentVersionId, item.SourceArtifactId,
                    item.SourceObjectKey, targetObjectKey, item.FileName, item.MediaType,
                    DateTimeOffset.UtcNow, ThumbnailGenerationJob.BackfillPriority), ct);
            }

            await audit.AppendAsync(new AuditEvent(Guid.NewGuid(), tenant.Current.TenantId,
                admin.User.UserId, AuditAction.ThumbnailBackfillQueued, "ThumbnailBackfill",
                Guid.NewGuid().ToString("D"), true, null,
                new Dictionary<string, string> { ["requestedLimit"] = limit.ToString(),
                    ["queuedCount"] = candidates.Count.ToString(),
                    ["profile"] = ThumbnailGenerationJob.CurrentProfile }, DateTimeOffset.UtcNow), ct);
            return Results.Ok(new ThumbnailBackfillResponse(candidates.Count, limit,
                ThumbnailGenerationJob.BackfillPriority));
        });
    }

    internal sealed record ThumbnailBackfillRequest(int? Limit);
    internal sealed record ThumbnailBackfillResponse(int QueuedCount, int RequestedLimit, int Priority);
}
