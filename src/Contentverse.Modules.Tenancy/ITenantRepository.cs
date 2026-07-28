namespace Contentverse.Modules.Tenancy;

public interface ITenantRepository
{
    ValueTask<TenantRecord?> FindByIdAsync(
        string tenantId,
        CancellationToken cancellationToken = default);
}
