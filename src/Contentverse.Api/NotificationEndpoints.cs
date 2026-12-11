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
        var personal = app.MapGroup("/api/me/notifications").RequireAuthorizationIfKeycloak(configuration);

        personal.MapGet("/", async (
            int? limit,
            string? cursor,
            UserNotificationView? view,
            ITenantContextAccessor tenant,
            IIdentityResolver identityResolver,
            IUserNotificationRepository repository,
            CancellationToken ct) =>
        {
            var user = await ResolveActiveUserAsync(tenant, identityResolver, ct);
            return user is null
                ? Results.Unauthorized()
                : Results.Ok(await repository.ListAsync(
                    tenant.Current.TenantId, user.UserId, limit ?? 20, cursor, view ?? UserNotificationView.All, ct));
        });

        personal.MapGet("/unread-count", async (
            ITenantContextAccessor tenant,
            IIdentityResolver identityResolver,
            IUserNotificationRepository repository,
            CancellationToken ct) =>
        {
            var user = await ResolveActiveUserAsync(tenant, identityResolver, ct);
            return user is null
                ? Results.Unauthorized()
                : Results.Ok(new { unreadCount = await repository.GetUnreadCountAsync(tenant.Current.TenantId, user.UserId, ct) });
        });

        personal.MapGet("/stream", async (
            HttpContext context,
            ITenantContextAccessor tenant,
            IIdentityResolver identityResolver,
            UserNotificationChangeFeed feed,
            CancellationToken ct) =>
        {
            var user = await ResolveActiveUserAsync(tenant, identityResolver, ct);
            if (user is null)
            {
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                return;
            }

            UserNotificationChangeSubscription subscription;
            try
            {
                subscription = feed.Subscribe(tenant.Current.TenantId);
            }
            catch (InvalidOperationException)
            {
                context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
                await context.Response.WriteAsJsonAsync(new
                {
                    error = "NotificationStreamCapacityReached",
                    message = "Live notification updates are temporarily at capacity. Polling remains available."
                }, ct);
                return;
            }

            await using (subscription)
            {
                context.Response.StatusCode = StatusCodes.Status200OK;
                context.Response.ContentType = "text/event-stream";
                context.Response.Headers.CacheControl = "no-cache, no-store";
                context.Response.Headers.Append("X-Accel-Buffering", "no");
                await context.Response.WriteAsync("retry: 3000\n\n", ct);
                await context.Response.Body.FlushAsync(ct);

                try
                {
                    while (!ct.IsCancellationRequested)
                    {
                        var hasChange = false;
                        using (var heartbeat = CancellationTokenSource.CreateLinkedTokenSource(ct))
                        {
                            heartbeat.CancelAfter(TimeSpan.FromSeconds(20));
                            try
                            {
                                await subscription.WaitAsync(heartbeat.Token);
                                hasChange = true;
                            }
                            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
                        }

                        if (hasChange)
                            await context.Response.WriteAsync("event: changed\ndata: {}\n\n", ct);
                        else
                            await context.Response.WriteAsync(": keep-alive\n\n", ct);
                        await context.Response.Body.FlushAsync(ct);
                    }
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
            }
        });

        personal.MapPost("/{notificationId:guid}/read", async (
            Guid notificationId,
            ITenantContextAccessor tenant,
            IIdentityResolver identityResolver,
            IUserNotificationRepository repository,
            CancellationToken ct) =>
        {
            var user = await ResolveActiveUserAsync(tenant, identityResolver, ct);
            if (user is null) return Results.Unauthorized();
            return await repository.MarkReadAsync(tenant.Current.TenantId, user.UserId, notificationId, ct)
                ? Results.NoContent()
                : Results.NotFound();
        });

        personal.MapPost("/read-all", async (
            ITenantContextAccessor tenant,
            IIdentityResolver identityResolver,
            IUserNotificationRepository repository,
            CancellationToken ct) =>
        {
            var user = await ResolveActiveUserAsync(tenant, identityResolver, ct);
            if (user is null) return Results.Unauthorized();
            return Results.Ok(new { updated = await repository.MarkAllReadAsync(tenant.Current.TenantId, user.UserId, ct) });
        });

        personal.MapPost("/clear-read", async (
            ITenantContextAccessor tenant,
            IIdentityResolver identityResolver,
            IUserNotificationRepository repository,
            CancellationToken ct) =>
        {
            var user = await ResolveActiveUserAsync(tenant, identityResolver, ct);
            if (user is null) return Results.Unauthorized();
            return Results.Ok(new { updated = await repository.DismissReadAsync(tenant.Current.TenantId, user.UserId, ct) });
        });

        personal.MapPost("/{notificationId:guid}/dismiss", async (
            Guid notificationId,
            ITenantContextAccessor tenant,
            IIdentityResolver identityResolver,
            IUserNotificationRepository repository,
            CancellationToken ct) =>
        {
            var user = await ResolveActiveUserAsync(tenant, identityResolver, ct);
            if (user is null) return Results.Unauthorized();
            return await repository.DismissAsync(tenant.Current.TenantId, user.UserId, notificationId, ct)
                ? Results.NoContent()
                : Results.NotFound();
        });

        var administration = app.MapGroup("/api/admin/notifications")
            .RequireAuthorizationIfKeycloak(configuration);
        administration.MapGet("/health", async (
            ITenantContextAccessor tenant,
            IIdentityResolver identityResolver,
            IEmailNotificationQueue queue,
            CancellationToken ct) =>
        {
            var admin = await SaasAdministrationEndpoints.ResolveTenantAdminAsync(
                tenant, identityResolver, ct);
            return admin.User is null
                ? admin.Error!
                : Results.Ok(await queue.GetHealthAsync(tenant.Current.TenantId, ct));
        });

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

    private static async ValueTask<ApplicationUser?> ResolveActiveUserAsync(
        ITenantContextAccessor tenant,
        IIdentityResolver identityResolver,
        CancellationToken cancellationToken)
    {
        var identity = await identityResolver.ResolveCurrentUserAsync(tenant.Current, cancellationToken);
        return identity.IsAuthenticated && identity.User is { IsActive: true } ? identity.User : null;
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
