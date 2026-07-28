namespace Contentverse.Modules.Licensing;

public interface ITenantEntitlementRepository
{
    ValueTask<TenantEntitlement?> FindActiveEntitlementAsync(
        string tenantId,
        string featureCode,
        DateTimeOffset at,
        CancellationToken cancellationToken = default);
}
