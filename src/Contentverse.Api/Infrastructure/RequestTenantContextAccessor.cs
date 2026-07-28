using Contentverse.Modules.Tenancy;

namespace Contentverse.Api.Infrastructure;

public sealed class RequestTenantContextAccessor(
    IHttpContextAccessor httpContextAccessor,
    DeploymentProfile deploymentProfile) : ITenantContextAccessor
{
    public TenantContext Current
    {
        get
        {
            var httpContext = httpContextAccessor.HttpContext
                ?? throw new InvalidOperationException("Tenant context requires an active HTTP request.");

            var tenantId = GetRequiredHeader(httpContext, "X-Contentverse-Tenant-Id");
            var displayName = GetOptionalHeader(httpContext, "X-Contentverse-Tenant-Name") ?? tenantId;
            return new TenantContext(tenantId, displayName, deploymentProfile.Mode);
        }
    }

    private static string GetRequiredHeader(HttpContext httpContext, string headerName)
    {
        var value = GetOptionalHeader(httpContext, headerName);

        return !string.IsNullOrWhiteSpace(value)
            ? value
            : throw new InvalidOperationException($"Required tenant header '{headerName}' was not provided.");
    }

    private static string? GetOptionalHeader(HttpContext httpContext, string headerName)
    {
        return httpContext.Request.Headers.TryGetValue(headerName, out var values)
            ? values.FirstOrDefault()
            : null;
    }
}
