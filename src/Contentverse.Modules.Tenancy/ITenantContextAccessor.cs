namespace Contentverse.Modules.Tenancy;

public interface ITenantContextAccessor
{
    TenantContext Current { get; }
}
