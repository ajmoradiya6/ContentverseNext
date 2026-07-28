using System.Net.Mail;
using Contentverse.Api.Infrastructure;
using Contentverse.Modules.Audit;
using Contentverse.Modules.Identity;
using Contentverse.Modules.Notifications;
using Contentverse.Modules.Tenancy;

namespace Contentverse.Api;

internal static class NotificationEndpoints
{
    public static void MapNotificationEndpoints(this WebApplication app, IConfiguration configuration)
    {
        var group = app.MapGroup("/notifications").RequireAuthorizationIfKeycloak(configuration);

        group.MapPost("/email", async (
            QueueEmailRequest request,
            HttpContext httpContext,
            ITenantContextAccessor tenant,
            IIdentityResolver identityResolver,
            IEmailNotificationQueue queue,
            IAuditTrail audit,
            CancellationToken ct) =>
        {
            var identity = await identityResolver.ResolveCurrentUserAsync(tenant.Current, ct);
            if (!identity.IsAuthenticated || identity.User is null) return Results.Unauthorized();
            if (!identity.User.CanManageDocuments())
                return Results.Json(new { error = "NotificationPermissionRequired", message = "DocumentManager or TenantAdmin role is required." }, statusCode: StatusCodes.Status403Forbidden);

            Validate(request);
            var idempotencyKey = httpContext.Request.Headers["Idempotency-Key"].FirstOrDefault();
            if (idempotencyKey?.Length > 200) throw new ArgumentException("Idempotency-Key cannot exceed 200 characters.");
            var correlationId = httpContext.Request.Headers["X-Correlation-Id"].FirstOrDefault() ?? httpContext.TraceIdentifier;
            var receipt = await queue.EnqueueAsync(new QueueEmailNotificationCommand(
                Guid.NewGuid(), tenant.Current.TenantId, request.RoomId, identity.User.UserId,
                idempotencyKey, correlationId, request.To, request.Cc ?? [], request.Bcc ?? [],
                request.Subject, request.Body, request.BodyFormat, 5, DateTimeOffset.UtcNow), ct);

            await audit.AppendAsync(new AuditEvent(
                Guid.NewGuid(), tenant.Current.TenantId, identity.User.UserId,
                AuditAction.EmailNotificationQueued, "EmailNotification", receipt.NotificationId.ToString(),
                true, null, new Dictionary<string, string>
                {
                    ["roomId"] = request.RoomId?.ToString() ?? string.Empty,
                    ["status"] = receipt.Status.ToString()
                }, DateTimeOffset.UtcNow), ct);

            return Results.Accepted($"/notifications/email/{receipt.NotificationId}", receipt);
        });

        group.MapGet("/email/{notificationId:guid}", async (
            Guid notificationId,
            ITenantContextAccessor tenant,
            IIdentityResolver identityResolver,
            IEmailNotificationQueue queue,
            CancellationToken ct) =>
        {
            var identity = await identityResolver.ResolveCurrentUserAsync(tenant.Current, ct);
            if (!identity.IsAuthenticated || identity.User is null) return Results.Unauthorized();
            var receipt = await queue.FindAsync(tenant.Current.TenantId, notificationId, ct);
            return receipt is null ? Results.NotFound() : Results.Ok(receipt);
        });
    }

    private static void Validate(QueueEmailRequest request)
    {
        if (request.To.Count is < 1 or > 100) throw new ArgumentException("Email requires 1 to 100 primary recipients.");
        if ((request.Cc?.Count ?? 0) + (request.Bcc?.Count ?? 0) > 100) throw new ArgumentException("CC and BCC recipient count cannot exceed 100.");
        foreach (var address in request.To.Concat(request.Cc ?? []).Concat(request.Bcc ?? []))
        {
            if (address.Length > 320) throw new ArgumentException("Email address is too long.");
            try
            {
                _ = new MailAddress(address);
            }
            catch (FormatException)
            {
                throw new ArgumentException("One or more email addresses are invalid.");
            }
        }
        if (string.IsNullOrWhiteSpace(request.Subject) || request.Subject.Length > 500)
            throw new ArgumentException("Subject is required and cannot exceed 500 characters.");
        if (request.Body.Length > 2_000_000) throw new ArgumentException("Email body cannot exceed 2 MB.");
    }

    internal sealed record QueueEmailRequest(
        Guid? RoomId,
        IReadOnlyList<string> To,
        IReadOnlyList<string>? Cc,
        IReadOnlyList<string>? Bcc,
        string Subject,
        string Body,
        EmailBodyFormat BodyFormat);
}
