using System.Text;
using Contentverse.Api.Infrastructure;
using Contentverse.Modules.Audit;
using Contentverse.Modules.Identity;
using Contentverse.Modules.Licensing;
using Contentverse.Modules.Repository;
using Contentverse.Modules.Tenancy;

namespace Contentverse.Api;

internal static class AdvancedSearchEndpoints
{
    public static void MapAdvancedSearchEndpoints(this WebApplication app, IConfiguration configuration)
    {
        var group = app.MapGroup("/api/advanced-search")
            .RequireAuthorizationIfKeycloak(configuration);

        group.MapGet("/fields", async (
            Guid roomId,
            Guid? documentTypeId,
            ITenantContextAccessor tenant,
            IIdentityResolver identity,
            ISaasAdministrationRepository saasAccess,
            DeploymentProfile deployment,
            IAdvancedSearchRepository repository,
            IRepositoryPermissionRepository repositoryPermissions,
            CancellationToken ct) =>
        {
            var access = await ResolveAccessAsync(
                tenant, identity, saasAccess, deployment, roomId, ct);
            if (access.Error is not null) return access.Error;
            if (!await RepositoryAuthorization.HasPermissionAsync(repositoryPermissions,
                    tenant.Current.TenantId, roomId, null, access.User!, RepositoryPermissionCodes.Browse, ct))
                return RepositoryAuthorization.Denied(RepositoryPermissionCodes.Browse);
            var fields = await repository.ListFieldsAsync(
                tenant.Current.TenantId, roomId, documentTypeId, ct);
            return Results.Ok(FilterPrivateSearchFields(fields, access.User!));
        });

        group.MapPost("", async (
            AdvancedSearchRequest request,
            ITenantContextAccessor tenant,
            IIdentityResolver identity,
            ISaasAdministrationRepository saasAccess,
            DeploymentProfile deployment,
            IAdvancedSearchRepository repository,
            IRepositoryPermissionRepository repositoryPermissions,
            CancellationToken ct) =>
        {
            var access = await ResolveAccessAsync(
                tenant, identity, saasAccess, deployment, request.Criteria.RoomId, ct);
            if (access.Error is not null) return access.Error;
            await ValidateAsync(repository, tenant.Current.TenantId, request, access.User!, ct);
            var page = await repository.SearchAsync(
                tenant.Current.TenantId, request, ct,
                RepositoryAuthorization.DocumentPrincipal(access.User!));
            return Results.Ok(page);
        });

        group.MapGet("/saved", async (
            ITenantContextAccessor tenant,
            IIdentityResolver identity,
            IAdvancedSearchRepository repository,
            CancellationToken ct) =>
        {
            var user = await DocumentEndpoints.ResolveActiveUserAsync(tenant, identity, ct);
            if (user is null) return Results.Unauthorized();
            var saved = await repository.ListSavedAsync(
                tenant.Current.TenantId, user.UserId, ct);
            return Results.Ok(FilterPrivateSavedSearches(saved, user));
        });

        group.MapPost("/saved", async (
            SaveSearchRequest request,
            ITenantContextAccessor tenant,
            IIdentityResolver identity,
            ISaasAdministrationRepository saasAccess,
            DeploymentProfile deployment,
            IAdvancedSearchRepository repository,
            CancellationToken ct) =>
        {
            var access = await ResolveAccessAsync(
                tenant, identity, saasAccess, deployment, request.Criteria.RoomId, ct);
            if (access.User is null) return access.Error!;
            await ValidateAsync(repository, tenant.Current.TenantId,
                new(request.Criteria, 0, 50), access.User, ct);
            var saved = await repository.SaveAsync(new(
                null, tenant.Current.TenantId, access.User.UserId,
                request.Name, request.Criteria, null), ct);
            return Results.Created($"/api/advanced-search/saved/{saved.SavedSearchId}", saved);
        });

        group.MapPut("/saved/{savedSearchId:guid}", async (
            Guid savedSearchId,
            SaveSearchRequest request,
            ITenantContextAccessor tenant,
            IIdentityResolver identity,
            ISaasAdministrationRepository saasAccess,
            DeploymentProfile deployment,
            IAdvancedSearchRepository repository,
            CancellationToken ct) =>
        {
            var access = await ResolveAccessAsync(
                tenant, identity, saasAccess, deployment, request.Criteria.RoomId, ct);
            if (access.User is null) return access.Error!;
            await ValidateAsync(repository, tenant.Current.TenantId,
                new(request.Criteria, 0, 50), access.User, ct);
            return Results.Ok(await repository.SaveAsync(new(
                savedSearchId, tenant.Current.TenantId, access.User.UserId,
                request.Name, request.Criteria, request.RowVersion), ct));
        });

        group.MapDelete("/saved/{savedSearchId:guid}", async (
            Guid savedSearchId,
            long rowVersion,
            ITenantContextAccessor tenant,
            IIdentityResolver identity,
            IAdvancedSearchRepository repository,
            CancellationToken ct) =>
        {
            var user = await DocumentEndpoints.ResolveActiveUserAsync(tenant, identity, ct);
            if (user is null) return Results.Unauthorized();
            await repository.DeleteSavedAsync(
                tenant.Current.TenantId, user.UserId, savedSearchId, rowVersion, ct);
            return Results.NoContent();
        });

        group.MapPost("/export", async (
            AdvancedSearchCriteria criteria,
            ITenantContextAccessor tenant,
            IIdentityResolver identity,
            ISaasAdministrationRepository saasAccess,
            DeploymentProfile deployment,
            IAdvancedSearchRepository repository,
            IRepositoryPermissionRepository repositoryPermissions,
            IAuditTrail audit,
            CancellationToken ct) =>
        {
            var access = await ResolveAccessAsync(
                tenant, identity, saasAccess, deployment, criteria.RoomId, ct);
            if (access.User is null) return access.Error!;
            var first = new AdvancedSearchRequest(criteria, 0, 200);
            await ValidateAsync(repository, tenant.Current.TenantId, first, access.User, ct);
            var all = new List<DocumentListItem>();
            var total = 0L;
            for (var skip = 0; skip < 5_000; skip += 200)
            {
                var page = await repository.SearchAsync(
                    tenant.Current.TenantId, first with { Skip = skip }, ct,
                    RepositoryAuthorization.DocumentPrincipal(access.User));
                total = page.Total;
                var downloadable = await repositoryPermissions.FilterDocumentsAsync(
                    tenant.Current.TenantId, page.Items.Select(value => value.DocumentId).ToArray(),
                    RepositoryAuthorization.Principal(access.User), RepositoryPermissionCodes.Download, ct);
                all.AddRange(page.Items.Where(value => downloadable.Contains(value.DocumentId)));
                if (all.Count >= page.Total || page.Items.Count == 0) break;
            }
            var csv = BuildCsv(all);
            await audit.AppendAsync(new(
                Guid.NewGuid(), tenant.Current.TenantId, access.User.UserId,
                AuditAction.AdvancedSearchExported, "AdvancedSearch", null, true, null,
                new Dictionary<string, string>
                {
                    ["roomId"] = criteria.RoomId.ToString(),
                    ["documentTypeId"] = criteria.DocumentTypeId?.ToString() ?? "Any",
                    ["fieldCriteriaCount"] = criteria.Fields.Count.ToString(),
                    ["exportedCount"] = all.Count.ToString(),
                    ["truncated"] = (total > all.Count).ToString()
                }, DateTimeOffset.UtcNow), ct);
            return Results.File(
                Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(csv)).ToArray(),
                "text/csv; charset=utf-8",
                $"contentverse-search-{DateTime.UtcNow:yyyyMMdd-HHmmss}.csv");
        });
    }

    private static async ValueTask ValidateAsync(
        IAdvancedSearchRepository repository,
        string tenantId,
        AdvancedSearchRequest request,
        ApplicationUser user,
        CancellationToken cancellationToken)
    {
        var fields = await repository.ListFieldsAsync(
            tenantId, request.Criteria.RoomId, request.Criteria.DocumentTypeId, cancellationToken);
        AdvancedSearchValidator.EnsureValid(request, FilterPrivateSearchFields(fields, user));
    }

    internal static IReadOnlyList<AdvancedSearchField> FilterPrivateSearchFields(
        IReadOnlyList<AdvancedSearchField> fields, ApplicationUser user)
        => user.CanManageDocuments() || user.CanAdministerTenant()
            ? fields
            : fields.Where(field => !field.FieldKey.Equals(
                "participant.verifiedContact", StringComparison.OrdinalIgnoreCase)).ToArray();

    internal static IReadOnlyList<SavedAdvancedSearch> FilterPrivateSavedSearches(
        IReadOnlyList<SavedAdvancedSearch> searches, ApplicationUser user)
        => user.CanManageDocuments() || user.CanAdministerTenant()
            ? searches
            : searches.Where(search => search.Criteria.Fields.All(field => !field.FieldKey.Equals(
                "participant.verifiedContact", StringComparison.OrdinalIgnoreCase))).ToArray();

    private static async ValueTask<(ApplicationUser? User, IResult? Error)> ResolveAccessAsync(
        ITenantContextAccessor tenant,
        IIdentityResolver identity,
        ISaasAdministrationRepository saasAccess,
        DeploymentProfile deployment,
        Guid roomId,
        CancellationToken cancellationToken)
    {
        var user = await DocumentEndpoints.ResolveActiveUserAsync(tenant, identity, cancellationToken);
        if (user is null) return (null, Results.Unauthorized());
        if (!await DocumentEndpoints.CanAccessRoomAsync(
                tenant, user, roomId, saasAccess, deployment, cancellationToken))
            return (null, Results.Json(
                new { error = "RoomAccessDenied" },
                statusCode: StatusCodes.Status403Forbidden));
        return (user, null);
    }

    private static string BuildCsv(IReadOnlyList<DocumentListItem> values)
    {
        var csv = new StringBuilder();
        csv.AppendLine("Document ID,Name,Document Type,Status,Content Type,Size Bytes,Created,Modified");
        foreach (var item in values)
        {
            csv.Append(Csv(item.DocumentId.ToString())).Append(',')
                .Append(Csv(item.Name)).Append(',')
                .Append(Csv(item.DocumentTypeName ?? "Legacy / unclassified")).Append(',')
                .Append(Csv(item.Status)).Append(',')
                .Append(Csv(item.ContentType)).Append(',')
                .Append(item.SizeBytes).Append(',')
                .Append(Csv(item.CreatedAt.ToString("O"))).Append(',')
                .AppendLine(Csv(item.ModifiedAt.ToString("O")));
        }
        return csv.ToString();
    }

    private static string Csv(string value)
    {
        var safe = value.Length > 0 && value[0] is '=' or '+' or '-' or '@'
            ? $"'{value}"
            : value;
        return $"\"{safe.Replace("\"", "\"\"")}\"";
    }

    internal sealed record SaveSearchRequest(
        string Name,
        AdvancedSearchCriteria Criteria,
        long? RowVersion);
}
