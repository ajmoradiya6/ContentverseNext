using Contentverse.Infrastructure.Storage;
using Contentverse.Modules.Audit;
using Contentverse.Modules.Identity;
using Contentverse.Modules.Repository;
using Contentverse.Modules.Tenancy;
using Contentverse.Modules.Workflows;

namespace Contentverse.Api;

public static class UserSignatureProfileEndpoints
{
    private const long MaximumAssetBytes = 1024 * 1024;
    private static readonly HashSet<string> AllowedMediaTypes =
        ["image/png", "image/jpeg", "image/webp"];

    public static IEndpointRouteBuilder MapUserSignatureProfileEndpoints(
        this IEndpointRouteBuilder app,
        IConfiguration configuration)
    {
        var group = app.MapGroup("/api/me/signature-profile")
            .RequireAuthorizationIfKeycloak(configuration);

        group.MapGet("/", async (
            ITenantContextAccessor tenant,
            IIdentityResolver identity,
            IUserSignatureProfileRepository profiles,
            CancellationToken ct) =>
        {
            var user = await DocumentEndpoints.ResolveActiveUserAsync(tenant, identity, ct);
            if (user?.CanonicalUserId is not Guid userId) return Results.Unauthorized();
            return Results.Ok(await profiles.FindAsync(tenant.Current.TenantId, userId, ct));
        });

        group.MapGet("/{kind}/content", async (
            string kind,
            HttpContext context,
            ITenantContextAccessor tenant,
            IIdentityResolver identity,
            IUserSignatureProfileRepository profiles,
            IEncryptedObjectStore objectStore,
            CancellationToken ct) =>
        {
            if (!TryKind(kind, out var assetKind)) return Results.NotFound();
            var user = await DocumentEndpoints.ResolveActiveUserAsync(tenant, identity, ct);
            if (user?.CanonicalUserId is not Guid userId) return Results.Unauthorized();
            var asset = await profiles.FindAssetAsync(tenant.Current.TenantId, userId, assetKind, ct);
            if (asset is null) return Results.NotFound();
            await using var output = new MemoryStream((int)asset.PlaintextSizeBytes);
            await objectStore.CopyToAsync(tenant.Current.TenantId, new(
                asset.ObjectId, asset.TenantId, asset.StorageId, asset.ObjectKey,
                asset.EncryptionKeyId, asset.MediaType, $"{kind}-profile", asset.PlaintextSizeBytes,
                asset.PlaintextSha256), output, ct);
            context.Response.Headers.CacheControl = "private, no-store";
            context.Response.Headers.Pragma = "no-cache";
            return Results.File(output.ToArray(), asset.MediaType);
        });

        group.MapPost("/{kind}/apply", async (
            string kind,
            ApplySignatureProfileRequest request,
            HttpContext context,
            ITenantContextAccessor tenant,
            IIdentityResolver identity,
            IUserSignatureProfileRepository profiles,
            IWorkflowRuntimeRepository runtime,
            IEncryptedObjectStore objectStore,
            IAuditTrail audit,
            CancellationToken ct) =>
        {
            if (!TryKind(kind, out var assetKind)) return Results.NotFound();
            var user = await DocumentEndpoints.ResolveActiveUserAsync(tenant, identity, ct);
            if (user?.CanonicalUserId is not Guid userId) return Results.Unauthorized();
            var task = await runtime.FindMyOpenTaskAsync(
                tenant.Current.TenantId, request.WorkItemId, user.UserId, userId,
                user.Roles.Concat(user.AccessProfiles.SelectMany(profile =>
                    new[] { profile.ProfileCode, profile.DisplayName }))
                    .ToHashSet(StringComparer.OrdinalIgnoreCase), ct);
            if (task is null) return Results.Forbid();
            var fieldName = request.FieldName?.Trim();
            if (string.IsNullOrWhiteSpace(fieldName) || fieldName.Length > 100 ||
                (task.RequiredSignatureFields.Count > 0 &&
                 !task.RequiredSignatureFields.Contains(fieldName, StringComparer.OrdinalIgnoreCase)))
                return Results.BadRequest(new { error = "SignatureProfileFieldInvalid", message = "Choose a required signature field for this task." });
            var asset = await profiles.FindAssetAsync(tenant.Current.TenantId, userId, assetKind, ct);
            if (asset is null) return Results.NotFound();
            await using var output = new MemoryStream((int)asset.PlaintextSizeBytes);
            await objectStore.CopyToAsync(tenant.Current.TenantId, new(
                asset.ObjectId, asset.TenantId, asset.StorageId, asset.ObjectKey,
                asset.EncryptionKeyId, asset.MediaType, $"{kind}-profile", asset.PlaintextSizeBytes,
                asset.PlaintextSha256), output, ct);
            await audit.AppendAsync(new(
                Guid.NewGuid(), tenant.Current.TenantId, user.UserId,
                AuditAction.UserSignatureProfileApplied, "WorkflowWorkItem", task.WorkItemId.ToString(),
                true, null, new Dictionary<string, string>
                {
                    ["kind"] = assetKind.ToString(),
                    ["fieldName"] = fieldName,
                    ["profileSha256"] = asset.PlaintextSha256,
                    ["documentId"] = task.DocumentId.ToString()
                }, DateTimeOffset.UtcNow), ct);
            context.Response.Headers.CacheControl = "private, no-store";
            context.Response.Headers.Pragma = "no-cache";
            return Results.File(output.ToArray(), asset.MediaType);
        });

        group.MapPut("/{kind}", async (
            string kind,
            HttpRequest request,
            ITenantContextAccessor tenant,
            IIdentityResolver identity,
            IUserSignatureProfileRepository profiles,
            IEncryptedObjectStore objectStore,
            IAuditTrail audit,
            ILoggerFactory loggerFactory,
            CancellationToken ct) =>
        {
            if (!TryKind(kind, out var assetKind)) return Results.NotFound();
            var user = await DocumentEndpoints.ResolveActiveUserAsync(tenant, identity, ct);
            if (user?.CanonicalUserId is not Guid userId) return Results.Unauthorized();
            if (!request.HasFormContentType)
                return Results.BadRequest(new { error = "SignatureProfileMultipartRequired", message = "Upload the profile image as multipart form data." });
            var form = await request.ReadFormAsync(ct);
            var file = form.Files.GetFile("file");
            if (file is null || file.Length is <= 0 or > MaximumAssetBytes)
                return Results.BadRequest(new { error = "SignatureProfileSizeInvalid", message = "Choose a signature image between 1 byte and 1 MB." });
            var mediaType = file.ContentType.Trim().ToLowerInvariant();
            if (!AllowedMediaTypes.Contains(mediaType))
                return Results.BadRequest(new { error = "SignatureProfileMediaTypeInvalid", message = "Use a PNG, JPEG, or WebP image." });

            await using var content = new MemoryStream((int)file.Length);
            await file.CopyToAsync(content, ct);
            if (!HasValidImageHeader(content.GetBuffer().AsSpan(0, (int)content.Length), mediaType))
                return Results.BadRequest(new { error = "SignatureProfileImageInvalid", message = "The uploaded file does not match its image type." });
            content.Position = 0;
            long? expected = long.TryParse(form["rowVersion"], out var rowVersion) && rowVersion > 0
                ? rowVersion
                : null;
            var objectId = Guid.NewGuid();
            var objectKey = UserSignatureObjectKey.Create(tenant.Current.TenantId, userId, assetKind, objectId);
            var stored = await objectStore.PutAsync(tenant.Current.TenantId, objectKey, content, ct);
            UserSignatureProfileChange change;
            try
            {
                change = await profiles.SaveAssetAsync(new(
                    tenant.Current.TenantId, userId, assetKind, stored, mediaType, user.UserId,
                    expected, objectStore.ProviderType, objectStore.DisplayName), ct);
            }
            catch
            {
                await objectStore.DeleteAsync(tenant.Current.TenantId, objectKey, ct);
                throw;
            }
            await DeleteReplacedObjectAsync(change.ReplacedObject, tenant.Current.TenantId,
                objectStore, profiles, loggerFactory.CreateLogger("UserSignatureProfiles"), ct);
            await AppendAuditAsync(audit, tenant.Current.TenantId, user.UserId,
                AuditAction.UserSignatureProfileSaved, userId, assetKind, stored.PlaintextSha256, ct);
            return Results.Ok(change.Profile);
        }).DisableAntiforgery();

        group.MapDelete("/{kind}", async (
            string kind,
            long rowVersion,
            ITenantContextAccessor tenant,
            IIdentityResolver identity,
            IUserSignatureProfileRepository profiles,
            IEncryptedObjectStore objectStore,
            IAuditTrail audit,
            ILoggerFactory loggerFactory,
            CancellationToken ct) =>
        {
            if (!TryKind(kind, out var assetKind)) return Results.NotFound();
            var user = await DocumentEndpoints.ResolveActiveUserAsync(tenant, identity, ct);
            if (user?.CanonicalUserId is not Guid userId) return Results.Unauthorized();
            if (await profiles.FindAssetAsync(tenant.Current.TenantId, userId, assetKind, ct) is null)
                return Results.NotFound();
            var change = await profiles.DeleteAssetAsync(
                tenant.Current.TenantId, userId, assetKind, user.UserId, rowVersion, ct);
            await DeleteReplacedObjectAsync(change.ReplacedObject, tenant.Current.TenantId,
                objectStore, profiles, loggerFactory.CreateLogger("UserSignatureProfiles"), ct);
            await AppendAuditAsync(audit, tenant.Current.TenantId, user.UserId,
                AuditAction.UserSignatureProfileDeleted, userId, assetKind, null, ct);
            return Results.Ok(change.Profile);
        });

        return app;
    }

    private static bool TryKind(string value, out UserSignatureAssetKind kind)
    {
        if (value.Equals("signature", StringComparison.OrdinalIgnoreCase))
        {
            kind = UserSignatureAssetKind.Signature;
            return true;
        }
        if (value.Equals("initials", StringComparison.OrdinalIgnoreCase))
        {
            kind = UserSignatureAssetKind.Initials;
            return true;
        }
        kind = default;
        return false;
    }

    private static bool HasValidImageHeader(ReadOnlySpan<byte> bytes, string mediaType) => mediaType switch
    {
        "image/png" => bytes.Length >= 8 && bytes[..8].SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }),
        "image/jpeg" => bytes.Length >= 3 && bytes[0] == 255 && bytes[1] == 216 && bytes[2] == 255,
        "image/webp" => bytes.Length >= 12 && bytes[..4].SequenceEqual("RIFF"u8) && bytes.Slice(8, 4).SequenceEqual("WEBP"u8),
        _ => false
    };

    private static async ValueTask DeleteReplacedObjectAsync(
        SignatureProfileStorageLocator? replaced,
        string tenantId,
        IEncryptedObjectStore objectStore,
        IUserSignatureProfileRepository profiles,
        ILogger logger,
        CancellationToken ct)
    {
        if (replaced is null) return;
        try
        {
            await objectStore.DeleteAsync(tenantId, replaced.ObjectKey, ct);
            await profiles.MarkObjectDeletedAsync(tenantId, replaced.ObjectId, ct);
        }
        catch (Exception exception)
        {
            logger.LogWarning("Signature profile object {ObjectId} remains queued for reconciliation; {ErrorType}.",
                replaced.ObjectId, exception.GetType().Name);
        }
    }

    private static ValueTask AppendAuditAsync(
        IAuditTrail audit,
        string tenantId,
        string actor,
        string action,
        Guid userId,
        UserSignatureAssetKind kind,
        string? sha256,
        CancellationToken ct) => audit.AppendAsync(new(
            Guid.NewGuid(), tenantId, actor, action, "UserSignatureProfile", userId.ToString(),
            true, null, new Dictionary<string, string>
            {
                ["kind"] = kind.ToString(),
                ["sha256"] = sha256 ?? string.Empty
            }, DateTimeOffset.UtcNow), ct);

    private sealed record ApplySignatureProfileRequest(Guid WorkItemId, string FieldName);
}
