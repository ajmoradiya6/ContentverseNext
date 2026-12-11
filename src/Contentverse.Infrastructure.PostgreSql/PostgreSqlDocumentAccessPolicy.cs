using Contentverse.Modules.Repository;
namespace Contentverse.Infrastructure.PostgreSql;

public sealed class PostgreSqlDocumentAccessPolicy(
    IRepositoryPermissionRepository repositoryPermissions) : IDocumentAccessPolicy
{
    public async ValueTask<bool> CanReadAsync(
        string tenantId,
        Guid documentId,
        DocumentAccessPrincipal principal,
        CancellationToken cancellationToken = default)
    {
        var readable = await FilterReadableAsync(tenantId, [documentId], principal, cancellationToken);
        return readable.Contains(documentId);
    }

    public async ValueTask<IReadOnlySet<Guid>> FilterReadableAsync(
        string tenantId,
        IReadOnlyCollection<Guid> documentIds,
        DocumentAccessPrincipal principal,
        CancellationToken cancellationToken = default)
    {
        if (documentIds.Count == 0) return new HashSet<Guid>();
        return await repositoryPermissions.FilterDocumentsAsync(
            tenantId,
            documentIds,
            new RepositoryPermissionPrincipal(
                principal.CanonicalUserId,
                principal.IsTenantAdministrator,
                principal.CanManageLicensing,
                principal.CanViewDocuments,
                principal.CanManageDocuments,
                principal.ExternalGroups ?? new HashSet<string>(StringComparer.OrdinalIgnoreCase)),
            RepositoryPermissionCodes.Read,
            cancellationToken);
    }
}
