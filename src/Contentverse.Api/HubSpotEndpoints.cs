using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Contentverse.Modules.Audit;
using Contentverse.Modules.Configuration;
using Contentverse.Modules.Identity;
using Contentverse.Modules.Notifications;
using Contentverse.Modules.Repository;
using Contentverse.Modules.Tenancy;
using Microsoft.AspNetCore.Http.Extensions;
using Microsoft.AspNetCore.Mvc;

namespace Contentverse.Api;

internal static class HubSpotEndpoints
{
    internal const string HttpClientName = "HubSpotApi";

    public static void MapHubSpotEndpoints(this WebApplication app, IConfiguration configuration)
    {
        var secured = app.MapGroup("/api/integrations/hubspot").RequireAuthorizationIfKeycloak(configuration);
        secured.MapGet("/records", async (Guid connectionId, string recordType, string? query, int? limit,
            ITenantContextAccessor tenant, IIdentityResolver identity, IIntegrationConnectionRepository connections,
            ISecretValueResolver secrets, IHttpClientFactory clients, CancellationToken ct) =>
        {
            var user = await DocumentEndpoints.ResolveActiveUserAsync(tenant, identity, ct);
            if (user is null) return Results.Unauthorized();
            if (!user.CanManageDocuments())
                return Results.Json(new { error = "DocumentPermissionRequired" }, statusCode: 403);
            var connection = await connections.FindAsync(tenant.Current.TenantId, connectionId, ct);
            var context = await ResolveAsync(connection, secrets, clients, ct);
            if (context is null) return Results.BadRequest(new { error = "HubSpotConnectionInvalid" });
            var normalized = HubSpotSettings.SupportedRecordTypes.FirstOrDefault(value =>
                value.Equals(recordType, StringComparison.OrdinalIgnoreCase));
            if (normalized is null || query?.Trim().Length > 3000)
                return Results.BadRequest(new { error = "HubSpotSearchInvalid" });

            var objectType = ApiObjectPlural(normalized);
            var properties = SearchProperties(normalized);
            using var request = Authorized(HttpMethod.Post,
                $"{context.Value.Settings.ApiBaseUri}/crm/objects/{context.Value.Settings.ApiVersion}/{objectType}/search",
                context.Value.AccessToken);
            request.Content = JsonContent.Create(new
            {
                query = query?.Trim() ?? string.Empty,
                limit = Math.Clamp(limit ?? 20, 1, 50),
                properties,
                filterGroups = Array.Empty<object>(),
                sorts = Array.Empty<string>()
            });
            using var response = await context.Value.Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!response.IsSuccessStatusCode)
                return Results.Json(new { error = "HubSpotSearchFailed", status = (int)response.StatusCode }, statusCode: 502);
            var body = await ExternalHttpContentReader.ReadAsStringAsync(response.Content,
                ExternalHttpContentReader.ReferenceBodyLimitBytes, ct);
            if (body is null)
                return Results.Json(new { error = "HubSpotSearchResponseTooLarge" }, statusCode: 502);
            using var json = JsonDocument.Parse(body);
            var results = json.RootElement.GetProperty("results").EnumerateArray().Select(item =>
            {
                var values = item.GetProperty("properties");
                return new
                {
                    recordId = item.GetProperty("id").GetString(),
                    recordType = normalized,
                    displayName = DisplayName(normalized, values),
                    detail = Detail(normalized, values)
                };
            }).ToArray();
            return Results.Ok(results);
        });

        app.MapGet("/api/integrations/hubspot/card", async (
            string recordType, string recordId, string portalId, HttpRequest request, IIntegrationConnectionRepository connections,
            IHubSpotDocumentLinkRepository links, IDocumentRepository documents, ISecretValueResolver secrets,
            CancellationToken ct) =>
        {
            if (!HubSpotId(portalId)) return Results.BadRequest();
            var matched = await connections.FindActiveByProviderSettingAsync(HubSpotSettings.ProviderCode,
                "portalId", portalId, ct);
            if (matched is null) return Results.NotFound();
            var validated = await ValidateHubSpotRequestAsync(matched.ConnectionId, request, connections, secrets, null, null, ct);
            if (validated is null) return Results.Unauthorized();
            if (!validated.Value.Settings.AppCardEnabled) return Results.NotFound();
            var normalized = HubSpotSettings.SupportedRecordTypes.FirstOrDefault(value =>
                value.Equals(recordType, StringComparison.OrdinalIgnoreCase));
            if (normalized is null || !HubSpotId(recordId)) return Results.BadRequest();
            var cardLinks = await links.ListForRecordAsync(validated.Value.Connection.TenantId,
                matched.ConnectionId, normalized, recordId, ct);
            var cards = new List<object>();
            foreach (var link in cardLinks.Take(25))
            {
                var manifest = await documents.GetManifestAsync(link.TenantId, link.DocumentId, link.SourceVersionId, ct);
                if (manifest is null) continue;
                cards.Add(new
                {
                    link.DocumentId,
                    link.SourceVersionId,
                    name = manifest.Document.Name,
                    version = $"{manifest.Version.VersionNumber}.{manifest.Version.RevisionNumber}",
                    workflowStatus = link.StatusSnapshot,
                    openUrl = link.DocumentUri,
                    updatedAt = link.UpdatedAt
                });
            }
            return Results.Ok(new { documents = cards, total = cards.Count });
        });

        app.MapPost("/api/integrations/hubspot/webhook", async (
            HttpRequest request, IIntegrationConnectionRepository connections, IHubSpotWebhookEventRepository events,
            ISecretValueResolver secrets, IAuditTrail audit, CancellationToken ct) =>
        {
            var bytes = await BoundedRequestBodyReader.ReadAsync(request, 1_048_576, ct);
            if (bytes is null) return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
            if (bytes.Length == 0) return Results.BadRequest();
            try
            {
                using var payload = JsonDocument.Parse(bytes);
                if (payload.RootElement.ValueKind != JsonValueKind.Array || payload.RootElement.GetArrayLength() is 0 or > 100)
                    return Results.BadRequest();
                var first = payload.RootElement.EnumerateArray().FirstOrDefault();
                var portalId = ScalarText(first, "portalId");
                if (!HubSpotId(portalId)) return Results.BadRequest();
                var matched = await connections.FindActiveByProviderSettingAsync(HubSpotSettings.ProviderCode,
                    "portalId", portalId, ct);
                if (matched is null) return Results.NotFound();
                var validated = await ValidateHubSpotRequestAsync(matched.ConnectionId, request, connections, secrets,
                    1_048_576, bytes, ct);
                if (validated is null) return Results.Unauthorized();
                var accepted = 0;
                foreach (var item in payload.RootElement.EnumerateArray())
                {
                    if (!string.Equals(ScalarText(item, "portalId"), portalId, StringComparison.Ordinal)) continue;
                    var subscription = Text(item, "subscriptionType") ?? string.Empty;
                    var recordType = subscription.StartsWith("deal.", StringComparison.OrdinalIgnoreCase) ? "Deal" :
                        subscription.StartsWith("ticket.", StringComparison.OrdinalIgnoreCase) ? "Ticket" : null;
                    var propertyName = Text(item, "propertyName");
                    if (recordType is null || !subscription.EndsWith(".propertyChange", StringComparison.OrdinalIgnoreCase)) continue;
                    var configuredProperty = recordType == "Deal" ? validated.Value.Settings.DealTriggerProperty :
                        validated.Value.Settings.TicketTriggerProperty;
                    if (!validated.Value.Settings.StartAssignedWorkflow ||
                        !string.Equals(propertyName, configuredProperty, StringComparison.OrdinalIgnoreCase)) continue;
                    var recordId = ScalarText(item, "objectId");
                    var eventId = ScalarText(item, "eventId");
                    if (!HubSpotId(recordId) || string.IsNullOrWhiteSpace(eventId) || eventId.Length > 100) continue;
                    var occurredAt = Milliseconds(item, "occurredAt") ?? DateTimeOffset.UtcNow;
                    if (await events.EnqueueAsync(new(Guid.NewGuid(), validated.Value.Connection.TenantId,
                        matched.ConnectionId, eventId, subscription, recordType, recordId, propertyName,
                        Text(item, "propertyValue"), occurredAt, item.GetRawText(), 5), ct)) accepted++;
                }
                if (accepted > 0)
                    await audit.AppendAsync(new(Guid.NewGuid(), validated.Value.Connection.TenantId, "hubspot",
                        AuditAction.HubSpotWebhookReceived, "IntegrationConnection", matched.ConnectionId.ToString(), true, null,
                        new Dictionary<string, string> { ["acceptedEvents"] = accepted.ToString() }, DateTimeOffset.UtcNow), ct);
                return Results.Accepted(value: new { accepted });
            }
            catch (JsonException) { return Results.BadRequest(); }
        }).WithMetadata(new RequestSizeLimitAttribute(1_048_576));
    }

    private static async ValueTask<(IntegrationConnection Connection, HubSpotSettings Settings, byte[]? Body)?>
        ValidateHubSpotRequestAsync(Guid connectionId, HttpRequest request,
            IIntegrationConnectionRepository connections, ISecretValueResolver secrets, int? bodyLimit,
            byte[]? suppliedBody, CancellationToken ct)
    {
        var connection = await connections.FindByIdAsync(connectionId, ct);
        if (connection is null || connection.ProviderCode != HubSpotSettings.ProviderCode ||
            connection.Status != IntegrationConnectionStatus.Active || string.IsNullOrWhiteSpace(connection.SecretReference) ||
            HubSpotSettings.Validate(connection.Settings, out var settings).Count > 0 || settings is null) return null;
        var secret = await secrets.ResolveAsync(connection.TenantId, connection.SecretReference, ct);
        if (string.IsNullOrWhiteSpace(secret)) return null;
        HubSpotOAuthCredential credential;
        try { credential = HubSpotOAuthCredential.Parse(secret); }
        catch (ArgumentException) { return null; }
        byte[]? body = suppliedBody;
        if (body is null && bodyLimit is not null)
        {
            body = await BoundedRequestBodyReader.ReadAsync(request, bodyLimit.Value, ct);
            if (body is null || body.Length == 0) return null;
        }
        if (!request.Headers.TryGetValue("X-HubSpot-Signature-v3", out var signature) ||
            !request.Headers.TryGetValue("X-HubSpot-Request-Timestamp", out var timestampText) ||
            !long.TryParse(timestampText, out var timestamp)) return null;
        DateTimeOffset occurred;
        try { occurred = DateTimeOffset.FromUnixTimeMilliseconds(timestamp); }
        catch (ArgumentOutOfRangeException) { return null; }
        if (Math.Abs((DateTimeOffset.UtcNow - occurred).TotalMinutes) > 5) return null;
        var uri = DecodeHubSpotUri(OriginalRequestUri(request));
        var source = request.Method + uri + (body is null ? string.Empty : Encoding.UTF8.GetString(body)) + timestampText;
        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(credential.ClientSecret));
        var expected = Convert.ToBase64String(hmac.ComputeHash(Encoding.UTF8.GetBytes(source)));
        if (!CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(expected), Encoding.UTF8.GetBytes(signature.ToString())))
            return null;
        return (connection, settings, body);
    }

    private static async ValueTask<(HubSpotSettings Settings, HttpClient Client, string AccessToken)?> ResolveAsync(
        IntegrationConnection? connection, ISecretValueResolver secrets, IHttpClientFactory clients, CancellationToken ct)
    {
        if (connection is null || connection.ProviderCode != HubSpotSettings.ProviderCode ||
            connection.Status != IntegrationConnectionStatus.Active || string.IsNullOrWhiteSpace(connection.SecretReference) ||
            HubSpotSettings.Validate(connection.Settings, out var settings).Count > 0 || settings is null) return null;
        var secret = await secrets.ResolveAsync(connection.TenantId, connection.SecretReference, ct);
        if (string.IsNullOrWhiteSpace(secret)) return null;
        var credential = HubSpotOAuthCredential.Parse(secret);
        var client = clients.CreateClient(HttpClientName);
        using var tokenRequest = new HttpRequestMessage(HttpMethod.Post, $"{settings.ApiBaseUri}/oauth/v3/token")
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "refresh_token", ["client_id"] = credential.ClientId,
                ["client_secret"] = credential.ClientSecret, ["refresh_token"] = credential.RefreshToken
            })
        };
        using var tokenResponse = await client.SendAsync(tokenRequest, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!tokenResponse.IsSuccessStatusCode) return null;
        var body = await ExternalHttpContentReader.ReadAsStringAsync(tokenResponse.Content,
            ExternalHttpContentReader.OAuthBodyLimitBytes, ct);
        if (body is null) return null;
        using var json = JsonDocument.Parse(body);
        var token = json.RootElement.GetProperty("access_token").GetString();
        return string.IsNullOrWhiteSpace(token) ? null : (settings, client, token);
    }

    private static HttpRequestMessage Authorized(HttpMethod method, string uri, string token)
    {
        var request = new HttpRequestMessage(method, uri);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        return request;
    }
    private static string ApiObjectPlural(string type) => type.ToLowerInvariant() switch
    { "company" => "companies", "contact" => "contacts", "deal" => "deals", "ticket" => "tickets", _ => throw new ArgumentOutOfRangeException(nameof(type)) };
    private static string[] SearchProperties(string type) => type switch
    { "Company" => ["name", "domain"], "Contact" => ["firstname", "lastname", "email"], "Deal" => ["dealname", "dealstage", "amount"], _ => ["subject", "hs_pipeline_stage", "hs_ticket_priority"] };
    private static string DisplayName(string type, JsonElement properties) => type switch
    {
        "Company" => Text(properties, "name") ?? "Unnamed company",
        "Contact" => string.Join(' ', new[] { Text(properties, "firstname"), Text(properties, "lastname") }.Where(v => !string.IsNullOrWhiteSpace(v))).Trim() is { Length: > 0 } name ? name : Text(properties, "email") ?? "Unnamed contact",
        "Deal" => Text(properties, "dealname") ?? "Unnamed deal",
        _ => Text(properties, "subject") ?? "Untitled ticket"
    };
    private static string? Detail(string type, JsonElement properties) => type switch
    { "Company" => Text(properties, "domain"), "Contact" => Text(properties, "email"), "Deal" => Text(properties, "dealstage"), _ => Text(properties, "hs_pipeline_stage") };
    private static string? Text(JsonElement root, string name) => root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    private static string ScalarText(JsonElement root, string name) => !root.TryGetProperty(name, out var value) ? string.Empty : value.ValueKind == JsonValueKind.String ? value.GetString() ?? string.Empty : value.GetRawText();
    private static DateTimeOffset? Milliseconds(JsonElement root, string name) => root.TryGetProperty(name, out var value) && value.TryGetInt64(out var milliseconds) ? DateTimeOffset.FromUnixTimeMilliseconds(milliseconds) : null;
    private static bool HubSpotId(string? value) => value?.Trim() is { Length: > 0 and <= 30 } id && id.All(char.IsDigit);
    private static string DecodeHubSpotUri(string uri) => new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    { ["%3A"] = ":", ["%2F"] = "/", ["%3F"] = "?", ["%40"] = "@", ["%21"] = "!", ["%24"] = "$", ["%27"] = "'", ["%28"] = "(", ["%29"] = ")", ["%2A"] = "*", ["%2C"] = ",", ["%3B"] = ";" }
        .Aggregate(uri, (current, pair) => current.Replace(pair.Key, pair.Value, StringComparison.OrdinalIgnoreCase));
    private static string OriginalRequestUri(HttpRequest request)
    {
        var scheme = request.Headers["X-Forwarded-Proto"].FirstOrDefault()?.Split(',')[0].Trim();
        var host = request.Headers["X-Forwarded-Host"].FirstOrDefault()?.Split(',')[0].Trim();
        return $"{(string.IsNullOrWhiteSpace(scheme) ? request.Scheme : scheme)}://" +
               $"{(string.IsNullOrWhiteSpace(host) ? request.Host.Value : host)}" +
               $"{request.PathBase}{request.Path}{request.QueryString}";
    }
}
