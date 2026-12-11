using Contentverse.Infrastructure.PostgreSql;
using Contentverse.Modules.Licensing;
using Contentverse.Platform.Time;

namespace Contentverse.Api;

internal static partial class VendorAdministrationEndpoints
{
    private static void MapCredentialEncryptionEndpoints(RouteGroupBuilder group, IConfiguration configuration)
    {
        group.MapGet("/security/credential-encryption", async (HttpContext context, IVendorUserRepository users,
            IVendorAdministrationRepository audit, CredentialEncryption encryption, ISystemClock clock, CancellationToken ct) =>
        {
            var access = await ResolveAccessAsync(context.User, configuration, users, clock.UtcNow, ct);
            if (access?.Role != VendorUserRole.Administrator) return Forbidden();
            context.Response.Headers.CacheControl = "no-store";
            await AuditAsync(audit, access, "CredentialEncryptionStatusViewed", null, context, clock.UtcNow, ct);
            return Results.Ok(new
            {
                configured = encryption.IsConfigured,
                activeKeyId = encryption.IsConfigured ? encryption.ActiveKeyId : null,
                storage = "Encrypted database",
                keyLocation = "Deployment-managed configuration outside the database",
                verifiedService = "API only; worker key access must also be verified by the deployment operator",
                rotation = "Provision a new key ID on every service and retain old keys. New writes use the active key; existing credentials remain readable using their original key. Bulk re-encryption is not yet available."
            });
        });
    }
}
