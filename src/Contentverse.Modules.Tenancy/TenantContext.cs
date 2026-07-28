using Contentverse.Platform.Deployment;

namespace Contentverse.Modules.Tenancy;

public sealed record TenantContext(
    string TenantId,
    string DisplayName,
    DeploymentMode DeploymentMode);
