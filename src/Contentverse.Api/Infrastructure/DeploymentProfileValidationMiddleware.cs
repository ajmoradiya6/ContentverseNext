using Contentverse.Modules.Tenancy;
using Microsoft.Extensions.Caching.Memory;

namespace Contentverse.Api.Infrastructure;

public sealed class DeploymentProfileValidationMiddleware(
    RequestDelegate next,
    DeploymentProfile deploymentProfile)
{
    public async Task InvokeAsync(
        HttpContext context,
        ITenantRepository tenants,
        IMemoryCache cache)
    {
        if (!context.Request.Headers.TryGetValue(
                "X-Contentverse-Tenant-Id",
                out var tenantValues)
            || string.IsNullOrWhiteSpace(tenantValues.FirstOrDefault()))
        {
            await next(context);
            return;
        }

        var tenantId = tenantValues.First()!.Trim();
        var tenant = await cache.GetOrCreateAsync(
            $"deployment-profile:tenant:{tenantId}",
            async entry =>
            {
                entry.AbsoluteExpirationRelativeToNow = TimeSpan.FromSeconds(30);
                return await tenants.FindByIdAsync(
                    tenantId,
                    context.RequestAborted);
            });

        if (tenant is null)
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            await context.Response.WriteAsJsonAsync(
                new
                {
                    error = "TenantNotFound",
                    message = $"Tenant '{tenantId}' is not registered."
                },
                context.RequestAborted);
            return;
        }

        deploymentProfile.EnsureTenantCompatible(tenant);
        await next(context);
    }
}
