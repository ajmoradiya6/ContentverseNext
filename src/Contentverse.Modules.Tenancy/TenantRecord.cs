using Contentverse.Platform.Deployment;

namespace Contentverse.Modules.Tenancy;

public sealed record TenantRecord(
    string TenantId,
    string DisplayName,
    DeploymentMode DeploymentMode,
    TenantStatus Status);
