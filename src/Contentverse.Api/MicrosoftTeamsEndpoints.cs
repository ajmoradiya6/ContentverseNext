using System.Net.Http.Headers;
using System.Text.Json;
using Contentverse.Modules.Audit;
using Contentverse.Modules.Configuration;
using Contentverse.Modules.Identity;
using Contentverse.Modules.Licensing;
using Contentverse.Modules.Notifications;
using Contentverse.Modules.Repository;
using Contentverse.Modules.Tenancy;
using Contentverse.Platform.Deployment;

namespace Contentverse.Api;

internal static class MicrosoftTeamsEndpoints
{
    internal const string HttpClientName = "MicrosoftTeamsGraph";

    public static void MapMicrosoftTeamsEndpoints(this WebApplication app, IConfiguration configuration)
    {
        var group = app.MapGroup("/api").RequireAuthorizationIfKeycloak(configuration);
        var shareDocuments = app.MapGroup("/api").RequireAuthorizationIfKeycloak(configuration)
            .RequireRepositoryDocumentPermission(RepositoryPermissionCodes.Share);

        group.MapGet("/teams/providers", async (Guid? documentId, ITenantContextAccessor tenant, IIdentityResolver identity,
            IIntegrationConnectionRepository connections, IDocumentRepository documents,
            IDocumentAccessPolicy documentAccess, IRepositoryPermissionRepository repositoryPermissions,
            CancellationToken ct) =>
        {
            var user = await DocumentEndpoints.ResolveActiveUserAsync(tenant, identity, ct);
            if (user is null) return Results.Unauthorized();
            if (!user.CanManageDocuments())
            {
                if (documentId is not Guid id)
                    return Results.Json(new { error = "DocumentContextRequired" }, statusCode: 403);
                var document = await documents.FindByIdAsync(tenant.Current.TenantId, id, ct);
                if (document?.RoomId is not Guid roomId) return Results.NotFound();
                if (!await documentAccess.CanReadAsync(
                        tenant.Current.TenantId, id, RepositoryAuthorization.DocumentPrincipal(user), ct)
                    || !await RepositoryAuthorization.HasPermissionAsync(
                        repositoryPermissions, tenant.Current.TenantId, roomId, document.FolderId,
                        user, RepositoryPermissionCodes.Share, ct))
                    return RepositoryAuthorization.Denied(RepositoryPermissionCodes.Share);
            }
            return Results.Ok((await connections.ListAsync(tenant.Current.TenantId, ct))
                .Where(value => value.ProviderCode == MicrosoftTeamsSettings.ProviderCode &&
                                value.Status == IntegrationConnectionStatus.Active)
                .Select(value => new { value.ConnectionId, value.ProviderCode, value.DisplayName }));
        });

        group.MapGet("/integrations/microsoft-teams/references", async (Guid connectionId, string kind, string? teamId,
            ITenantContextAccessor tenant, IIdentityResolver identity, IIntegrationConnectionRepository connections,
            ISecretValueResolver secrets, IHttpClientFactory clients, CancellationToken ct) =>
        {
            var user = await DocumentEndpoints.ResolveActiveUserAsync(tenant, identity, ct);
            if (user is null) return Results.Unauthorized();
            if (!user.CanManageDocuments())
                return Results.Json(new { error = "DocumentPermissionRequired" }, statusCode: 403);
            if (kind is not ("teams" or "channels")) return Results.BadRequest(new { error = "TeamsReferenceKindInvalid" });
            var resolved = await ResolveAsync(tenant.Current.TenantId, connectionId, connections, secrets, clients, ct);
            if (resolved is null) return Results.BadRequest(new { error = "MicrosoftTeamsConnectionInvalid" });
            var (_, client, token) = resolved.Value;
            var uri = kind == "teams"
                ? "https://graph.microsoft.com/v1.0/groups?$filter=resourceProvisioningOptions/Any(value:value%20eq%20'Team')&$select=id,displayName&$top=100"
                : Guid.TryParse(teamId, out var parsedTeam) && parsedTeam != Guid.Empty
                    ? $"https://graph.microsoft.com/v1.0/teams/{parsedTeam:D}/channels?$select=id,displayName,membershipType"
                    : null;
            if (uri is null) return Results.BadRequest(new { error = "MicrosoftTeamIdInvalid" });
            using var request = Authorized(HttpMethod.Get, uri, token);
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!response.IsSuccessStatusCode)
                return Results.Json(new { error = "MicrosoftTeamsLookupFailed", status = (int)response.StatusCode }, statusCode: 502);
            var body = await ExternalHttpContentReader.ReadAsStringAsync(response.Content,
                ExternalHttpContentReader.ReferenceBodyLimitBytes, ct);
            if (body is null)
                return Results.Json(new { error = "MicrosoftTeamsLookupResponseTooLarge" }, statusCode: 502);
            using var json = JsonDocument.Parse(body);
            if (!json.RootElement.TryGetProperty("value", out var values)) return Results.Ok(Array.Empty<object>());
            return Results.Ok(values.EnumerateArray().Select(value => new
            {
                id = value.GetProperty("id").GetString(),
                name = value.TryGetProperty("displayName", out var name) ? name.GetString() : null,
                detail = value.TryGetProperty("membershipType", out var membership) ? membership.GetString() : null
            }).ToArray());
        });

        shareDocuments.MapPost("/documents/{documentId:guid}/teams-shares", async (Guid documentId, TeamsShareRequest request,
            ITenantContextAccessor tenant, IIdentityResolver identity, IDocumentRepository documents,
            IIntegrationConnectionRepository connections, ISaasAdministrationRepository access,
            DeploymentProfile deployment, IAuditTrail audit, CancellationToken ct) =>
        {
            var user = await DocumentEndpoints.ResolveActiveUserAsync(tenant, identity, ct);
            if (user is null) return Results.Unauthorized();
            var document = await documents.FindByIdAsync(tenant.Current.TenantId, documentId, ct);
            if (document?.RoomId is not Guid roomId) return Results.NotFound();
            if (!await DocumentEndpoints.CanAccessRoomAsync(tenant, user, roomId, access, deployment, ct))
                return Results.Json(new { error = "RoomAccessDenied" }, statusCode: 403);
            var connection = await connections.FindAsync(tenant.Current.TenantId, request.ConnectionId, ct);
            if (connection is null || connection.ProviderCode != MicrosoftTeamsSettings.ProviderCode ||
                connection.Status != IntegrationConnectionStatus.Active ||
                MicrosoftTeamsSettings.Validate(connection.Settings, out _).Count > 0 ||
                string.IsNullOrWhiteSpace(connection.SecretReference))
                return Results.BadRequest(new { error = "MicrosoftTeamsConnectionInvalid" });
            var eventId = Guid.NewGuid();
            await audit.AppendAsync(new AuditEvent(eventId, tenant.Current.TenantId, user.UserId,
                AuditAction.TeamsDocumentShareRequested, "Document", documentId.ToString(), true, null,
                new Dictionary<string, string>
                {
                    ["connectionId"] = connection.ConnectionId.ToString(),
                    ["documentId"] = documentId.ToString()
                }, DateTimeOffset.UtcNow), ct);
            return Results.Accepted($"/api/admin/integrations/executions", new
            {
                deliveryRequestId = eventId,
                connectionId = connection.ConnectionId,
                status = "Queued"
            });
        });
    }

    internal static async ValueTask<(MicrosoftTeamsSettings Settings, HttpClient Client, string Token)?> ResolveAsync(
        string tenantId, Guid connectionId, IIntegrationConnectionRepository connections,
        ISecretValueResolver secrets, IHttpClientFactory clients, CancellationToken ct)
    {
        var connection = await connections.FindAsync(tenantId, connectionId, ct);
        if (connection is null || connection.ProviderCode != MicrosoftTeamsSettings.ProviderCode ||
            connection.Status != IntegrationConnectionStatus.Active ||
            MicrosoftTeamsSettings.Validate(connection.Settings, out var settings).Count > 0 || settings is null ||
            string.IsNullOrWhiteSpace(connection.SecretReference)) return null;
        var secret = await secrets.ResolveAsync(tenantId, connection.SecretReference, ct);
        if (string.IsNullOrWhiteSpace(secret)) return null;
        var credential = MicrosoftTeamsCredential.Parse(secret);
        var client = clients.CreateClient(HttpClientName);
        return (settings, client, await AuthenticateAsync(client, credential, ct));
    }

    internal static async ValueTask<string> AuthenticateAsync(HttpClient client, MicrosoftTeamsCredential credential,
        CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post,
            $"https://login.microsoftonline.com/{Uri.EscapeDataString(credential.TenantId)}/oauth2/v2.0/token")
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["client_id"] = credential.ClientId,
                ["client_secret"] = credential.ClientSecret,
                ["scope"] = "https://graph.microsoft.com/.default",
                ["grant_type"] = "client_credentials"
            })
        };
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException($"Microsoft identity platform returned HTTP {(int)response.StatusCode}.");
        var body = await ExternalHttpContentReader.ReadAsStringAsync(response.Content,
            ExternalHttpContentReader.OAuthBodyLimitBytes, ct);
        if (body is null)
            throw new HttpRequestException("Microsoft identity platform response exceeded the configured size limit.");
        using var json = JsonDocument.Parse(body);
        return json.RootElement.GetProperty("access_token").GetString()
            ?? throw new JsonException("Microsoft Graph OAuth token was missing.");
    }

    internal static HttpRequestMessage Authorized(HttpMethod method, string uri, string token)
    {
        var request = new HttpRequestMessage(method, uri);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return request;
    }

    internal sealed record TeamsShareRequest(Guid ConnectionId);
}
