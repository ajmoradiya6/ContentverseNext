using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text.Json;
using Contentverse.Modules.Audit;
using Contentverse.Modules.Capture;
using Contentverse.Modules.Configuration;
using Contentverse.Modules.Identity;
using Contentverse.Modules.Notifications;
using Contentverse.Modules.Tenancy;
using Npgsql;

namespace Contentverse.Api;

internal static class CloudImportEndpoints
{
    public static void MapCloudImportEndpoints(this WebApplication app, IConfiguration configuration)
    {
        var allowedHosts = configuration.GetSection("CloudImport:AllowedHosts").GetChildren()
            .Select(item => item.Value).Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(value => value!.Trim()).ToArray();
        var group = app.MapGroup("/admin/cloud-import").RequireAuthorizationIfKeycloak(configuration);

        group.MapGet("/connectors", async (ITenantContextAccessor tenant, IIdentityResolver identity,
            ICloudImportRepository repository, CancellationToken ct) =>
        {
            var user = await ResolveManagerAsync(tenant, identity, ct);
            return user is null ? Results.Forbid() : Results.Ok(await repository.ListConnectorsAsync(tenant.Current.TenantId, ct));
        });

        group.MapPut("/connectors/{connectorId:guid}", async (Guid connectorId, SaveConnectorRequest request,
            ITenantContextAccessor tenant, IIdentityResolver identity, ICloudImportRepository repository,
            IAuditTrail audit, CancellationToken ct) =>
        {
            var user = await ResolveManagerAsync(tenant, identity, ct);
            if (user is null) return Results.Forbid();
            if (!ValidConnector(request, allowedHosts, out var error)) return Results.BadRequest(new { error });
            try
            {
                var saved = await repository.SaveConnectorAsync(new(connectorId, tenant.Current.TenantId,
                    request.Name, request.ProviderType, request.ProviderType == "GoogleDrive" ? GoogleDriveApiRoot : request.CatalogUri,
                    request.RootPrefix ?? string.Empty,
                    request.AuthenticationMode, request.AuthenticationHeader, request.SecretReference,
                    request.DefaultCaptureProfileId, request.IsEnabled, request.ExpectedRowVersion, user.UserId), ct);
                await audit.AppendAsync(new AuditEvent(Guid.NewGuid(), tenant.Current.TenantId, user.UserId,
                    AuditAction.CloudImportConnectorSaved, "CloudImportConnector", connectorId.ToString(), true, null,
                    new Dictionary<string, string> { ["providerType"] = saved.ProviderType, ["enabled"] = saved.IsEnabled.ToString() },
                    DateTimeOffset.UtcNow), ct);
                return Results.Ok(saved);
            }
            catch (Exception exception) when (exception is CaptureStateException or CaptureConcurrencyException or PostgresException)
            {
                return Results.Conflict(new { error = "CloudConnectorConflict" });
            }
        });

        group.MapPost("/connectors/{connectorId:guid}/test", async (Guid connectorId,
            ITenantContextAccessor tenant, IIdentityResolver identity, ICloudImportRepository repository,
            ISecretValueResolver secrets, IHttpClientFactory clients, IAuditTrail audit, CancellationToken ct) =>
        {
            var user = await ResolveManagerAsync(tenant, identity, ct);
            if (user is null) return Results.Forbid();
            var connector = await repository.FindConnectorAsync(tenant.Current.TenantId, connectorId, ct);
            if (connector is null) return Results.NotFound();

            string? failure = null;
            try
            {
                if (connector.ProviderType == "GoogleDrive")
                {
                    failure = await TestGoogleDriveAsync(connector, secrets, clients, ct);
                }
                else
                {
                    var uri = AppendQuery(new Uri(connector.CatalogUri), connector.RootPrefix, null, 1);
                    using var request = new HttpRequestMessage(HttpMethod.Get, uri);
                    var credentialError = await AddAuthenticationAsync(request, connector, secrets, ct);
                    if (credentialError is not null) failure = credentialError;
                    else
                    {
                        using var response = await clients.CreateClient("CaptureRemoteImport")
                            .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
                        if (!response.IsSuccessStatusCode) failure = $"Catalog returned HTTP {(int)response.StatusCode}.";
                        else
                        {
                            var page = await response.Content.ReadFromJsonAsync<ObjectCatalogPage>(cancellationToken: ct);
                            if (page?.Items is null || page.Items.Count > 500 || page.Items.Any(item => !ValidCatalogItem(item, allowedHosts)))
                                failure = "Catalog returned an invalid or unsafe response.";
                        }
                    }
                }
            }
            catch (HttpRequestException) { failure = "Cloud catalog could not be reached."; }
            catch (TaskCanceledException) when (!ct.IsCancellationRequested) { failure = "Cloud catalog timed out."; }
            catch (JsonException) { failure = "Cloud catalog returned invalid JSON."; }

            await repository.RecordConnectorTestAsync(tenant.Current.TenantId, connectorId, failure is null, failure, ct);
            await audit.AppendAsync(new AuditEvent(Guid.NewGuid(), tenant.Current.TenantId, user.UserId,
                AuditAction.CloudImportConnectorTested, "CloudImportConnector", connectorId.ToString(), failure is null,
                failure, new Dictionary<string, string> { ["providerType"] = connector.ProviderType },
                DateTimeOffset.UtcNow), ct);
            return failure is null
                ? Results.Ok(new { succeeded = true, testedAt = DateTimeOffset.UtcNow })
                : Results.Problem(statusCode: 502, title: "Connection test failed", detail: failure);
        });

        group.MapGet("/connectors/{connectorId:guid}/objects", async (Guid connectorId, string? prefix,
            string? cursor, int? limit, ITenantContextAccessor tenant, IIdentityResolver identity,
            ICloudImportRepository repository, ISecretValueResolver secrets, IHttpClientFactory clients,
            CancellationToken ct) =>
        {
            var user = await ResolveManagerAsync(tenant, identity, ct);
            if (user is null) return Results.Forbid();
            var connector = await repository.FindConnectorAsync(tenant.Current.TenantId, connectorId, ct);
            if (connector is null || !connector.IsEnabled) return Results.NotFound();
            if (!ValidPrefix(prefix) || !ValidPrefix(connector.RootPrefix)) return Results.BadRequest(new { error = "CloudPrefixInvalid" });
            if (connector.ProviderType == "GoogleDrive")
            {
                try
                {
                    var page = await LoadGoogleDrivePageAsync(connector, prefix, cursor,
                        Math.Clamp(limit ?? 100, 1, 500), secrets, clients, ct);
                    return Results.Ok(page);
                }
                catch (ArgumentException exception) when (exception.Message == "GoogleDriveFolderInvalid")
                {
                    return Results.BadRequest(new { error = "GoogleDriveFolderInvalid" });
                }
                catch (ArgumentException)
                {
                    return Results.Problem(statusCode: 503, title: "Google Drive credential is unavailable or invalid.");
                }
                catch (HttpRequestException)
                {
                    return Results.Problem(statusCode: 502, title: "Google Drive request failed.");
                }
                catch (JsonException) { return Results.Problem(statusCode: 502, title: "Google Drive returned invalid JSON."); }
            }
            var requestedPrefix = JoinPrefix(connector.RootPrefix, prefix);
            var uri = AppendQuery(new Uri(connector.CatalogUri), requestedPrefix, cursor, Math.Clamp(limit ?? 100, 1, 500));
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            if (connector.AuthenticationMode != "None")
            {
                var secret = connector.SecretReference is null ? null : await secrets.ResolveAsync(connector.TenantId, connector.SecretReference, ct);
                if (string.IsNullOrWhiteSpace(secret)) return Results.Problem(statusCode: 503, title: "Cloud connector credential is unavailable.");
                if (connector.AuthenticationMode == "Bearer") request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", secret);
                else request.Headers.TryAddWithoutValidation(connector.AuthenticationHeader!, secret);
            }
            HttpResponseMessage response;
            try
            {
                response = await clients.CreateClient("CaptureRemoteImport").SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            }
            catch (HttpRequestException) { return Results.Problem(statusCode: 502, title: "Cloud catalog could not be reached."); }
            catch (TaskCanceledException) when (!ct.IsCancellationRequested) { return Results.Problem(statusCode: 504, title: "Cloud catalog timed out."); }
            using (response)
            {
                if (!response.IsSuccessStatusCode) return Results.Problem(statusCode: 502, title: "Cloud catalog rejected the request.");
                var page = await response.Content.ReadFromJsonAsync<ObjectCatalogPage>(cancellationToken: ct);
                if (page?.Items is null || page.Items.Count > 500) return Results.Problem(statusCode: 502, title: "Cloud catalog returned an invalid page.");
                var safeItems = new List<ObjectCatalogItem>(page.Items.Count);
                foreach (var item in page.Items)
                {
                    if (!ValidCatalogItem(item, allowedHosts)) return Results.Problem(statusCode: 502, title: "Cloud catalog returned an unsafe object reference.");
                    safeItems.Add(item with { DownloadUri = item.DownloadUri.Trim() });
                }
                return Results.Ok(new ObjectCatalogPage(safeItems, page.NextCursor));
            }
        });

        group.MapGet("/watches", async (ITenantContextAccessor tenant, IIdentityResolver identity,
            ICloudImportRepository repository, CancellationToken ct) =>
        {
            var user = await ResolveManagerAsync(tenant, identity, ct);
            return user is null ? Results.Forbid() : Results.Ok(await repository.ListWatchesAsync(tenant.Current.TenantId, ct));
        });

        group.MapPut("/watches/{watchId:guid}", async (Guid watchId, SaveWatchRequest request,
            ITenantContextAccessor tenant, IIdentityResolver identity, ICloudImportRepository repository,
            IAuditTrail audit, CancellationToken ct) =>
        {
            var user = await ResolveManagerAsync(tenant, identity, ct);
            if (user is null) return Results.Forbid();
            if (string.IsNullOrWhiteSpace(request.Name) || request.Name.Trim().Length > 120 || !ValidPrefix(request.Prefix) ||
                request.IntervalMinutes is < 5 or > 10080 || request.CaptureProfileId == Guid.Empty)
                return Results.BadRequest(new { error = "CloudWatchInvalid" });
            try
            {
                var saved = await repository.SaveWatchAsync(new(watchId, tenant.Current.TenantId, request.ConnectorId,
                    request.Name, request.Prefix ?? string.Empty, request.CaptureProfileId, request.IntervalMinutes,
                    request.IsEnabled, request.ExpectedRowVersion, user.UserId), ct);
                await audit.AppendAsync(new AuditEvent(Guid.NewGuid(), tenant.Current.TenantId, user.UserId,
                    AuditAction.CloudImportWatchSaved, "CloudImportWatch", watchId.ToString(), true, null,
                    new Dictionary<string, string> { ["enabled"] = saved.IsEnabled.ToString(), ["intervalMinutes"] = saved.IntervalMinutes.ToString() },
                    DateTimeOffset.UtcNow), ct);
                return Results.Ok(saved);
            }
            catch (Exception exception) when (exception is CaptureStateException or CaptureNotFoundException or CaptureConcurrencyException or PostgresException)
            {
                return Results.Conflict(new { error = "CloudWatchConflict" });
            }
        });

        group.MapPost("/watches/{watchId:guid}/run", async (Guid watchId,
            ITenantContextAccessor tenant, IIdentityResolver identity, ICloudImportRepository repository,
            IAuditTrail audit, CancellationToken ct) =>
        {
            var user = await ResolveManagerAsync(tenant, identity, ct);
            if (user is null) return Results.Forbid();
            if (!await repository.RequestWatchRunAsync(tenant.Current.TenantId, watchId, ct))
                return Results.NotFound();
            await audit.AppendAsync(new AuditEvent(Guid.NewGuid(), tenant.Current.TenantId, user.UserId,
                AuditAction.CloudImportWatchRunRequested, "CloudImportWatch", watchId.ToString(), true, null,
                new Dictionary<string, string>(), DateTimeOffset.UtcNow), ct);
            return Results.Accepted();
        });
    }

    private static async ValueTask<ApplicationUser?> ResolveManagerAsync(ITenantContextAccessor tenant, IIdentityResolver identity, CancellationToken ct)
    {
        var user = await DocumentEndpoints.ResolveActiveUserAsync(tenant, identity, ct);
        return user is not null && user.CanManageDocuments() ? user : null;
    }

    private const string GoogleDriveApiRoot = "https://www.googleapis.com/drive/v3";

    private static async ValueTask<string?> AddAuthenticationAsync(HttpRequestMessage request,
        CloudImportConnector connector, ISecretValueResolver secrets, CancellationToken ct)
    {
        if (connector.AuthenticationMode == "None") return null;
        var secret = connector.SecretReference is null
            ? null
            : await secrets.ResolveAsync(connector.TenantId, connector.SecretReference, ct);
        if (string.IsNullOrWhiteSpace(secret)) return "Cloud connector credential is unavailable.";
        if (connector.AuthenticationMode == "Bearer")
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", secret);
        else
            request.Headers.TryAddWithoutValidation(connector.AuthenticationHeader!, secret);
        return null;
    }

    private static async ValueTask<string?> TestGoogleDriveAsync(CloudImportConnector connector,
        ISecretValueResolver secrets, IHttpClientFactory clients, CancellationToken ct)
    {
        try
        {
            var token = await GetGoogleDriveAccessTokenAsync(connector, secrets, clients, ct);
            var folderId = string.IsNullOrWhiteSpace(connector.RootPrefix) ? "root" : connector.RootPrefix.Trim();
            using var request = new HttpRequestMessage(HttpMethod.Get,
                $"{GoogleDriveApiRoot}/files/{Uri.EscapeDataString(folderId)}?supportsAllDrives=true&fields=id,name,mimeType,driveId");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using var response = await clients.CreateClient("CaptureRemoteImport")
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!response.IsSuccessStatusCode) return $"Google Drive returned HTTP {(int)response.StatusCode}.";
            var folder = await response.Content.ReadFromJsonAsync<GoogleDriveFile>(cancellationToken: ct);
            return folder?.MimeType == "application/vnd.google-apps.folder" ? null : "The Google Drive folder ID is invalid.";
        }
        catch (ArgumentException) { return "Google Drive credential is unavailable or invalid."; }
        catch (HttpRequestException) { return "Google Drive could not complete the connection test."; }
        catch (JsonException) { return "Google Drive returned invalid JSON."; }
    }

    private static async ValueTask<ObjectCatalogPage> LoadGoogleDrivePageAsync(CloudImportConnector connector,
        string? folderId, string? cursor, int limit, ISecretValueResolver secrets, IHttpClientFactory clients,
        CancellationToken ct)
    {
        var token = await GetGoogleDriveAccessTokenAsync(connector, secrets, clients, ct);
        var folder = string.IsNullOrWhiteSpace(folderId) ? connector.RootPrefix : folderId;
        folder = string.IsNullOrWhiteSpace(folder) ? "root" : folder.Trim();
        if (!ValidGoogleDriveId(folder)) throw new ArgumentException("GoogleDriveFolderInvalid");
        var query = $"'{folder.Replace("'", "\\'")}' in parents and trashed=false";
        var uri = $"{GoogleDriveApiRoot}/files?q={Uri.EscapeDataString(query)}&pageSize={limit}" +
            $"&supportsAllDrives=true&includeItemsFromAllDrives=true&orderBy=folder,name" +
            $"&fields=nextPageToken,files(id,name,mimeType,size,modifiedTime,md5Checksum,capabilities(canDownload))" +
            (string.IsNullOrWhiteSpace(cursor) ? string.Empty : $"&pageToken={Uri.EscapeDataString(cursor)}");
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await clients.CreateClient("CaptureRemoteImport")
            .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!response.IsSuccessStatusCode) throw new HttpRequestException($"Google Drive returned HTTP {(int)response.StatusCode}.");
        var page = await response.Content.ReadFromJsonAsync<GoogleDriveFilePage>(cancellationToken: ct)
            ?? throw new JsonException();
        var items = (page.Files ?? []).Where(file => file.Capabilities?.CanDownload == true && SupportedGoogleMediaType(file.MimeType) &&
                long.TryParse(file.Size, out var size) && size is > 0 and <= 67_108_864)
            .Select(file => new ObjectCatalogItem(file.Id, file.Name, long.Parse(file.Size!), file.MimeType,
                file.ModifiedTime, $"{GoogleDriveApiRoot}/files/{Uri.EscapeDataString(file.Id)}?alt=media&supportsAllDrives=true",
                null)).ToArray();
        return new(items, page.NextPageToken);
    }

    private static async ValueTask<string> GetGoogleDriveAccessTokenAsync(CloudImportConnector connector,
        ISecretValueResolver secrets, IHttpClientFactory clients, CancellationToken ct)
    {
        var secret = connector.SecretReference is null ? null : await secrets.ResolveAsync(connector.TenantId, connector.SecretReference, ct);
        if (string.IsNullOrWhiteSpace(secret)) throw new ArgumentException("Google Drive OAuth credential is unavailable.");
        var credential = GoogleDriveOAuthCredential.Parse(secret);
        using var request = new HttpRequestMessage(HttpMethod.Post, "https://oauth2.googleapis.com/token")
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["client_id"] = credential.ClientId, ["client_secret"] = credential.ClientSecret,
                ["refresh_token"] = credential.RefreshToken, ["grant_type"] = "refresh_token"
            })
        };
        using var response = await clients.CreateClient("CaptureRemoteImport")
            .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!response.IsSuccessStatusCode) throw new HttpRequestException($"Google OAuth returned HTTP {(int)response.StatusCode}.");
        var body = await ExternalHttpContentReader.ReadAsStringAsync(response.Content,
            ExternalHttpContentReader.OAuthBodyLimitBytes, ct);
        if (body is null) throw new HttpRequestException("Google OAuth response exceeded the configured size limit.");
        using var document = JsonDocument.Parse(body);
        var token = document.RootElement.GetProperty("access_token").GetString();
        return string.IsNullOrWhiteSpace(token) ? throw new JsonException() : token;
    }

    private static bool ValidConnector(SaveConnectorRequest value, IReadOnlyList<string> allowedHosts, out string error)
    {
        error = "CloudConnectorInvalid";
        if (value.ProviderType == "GoogleDrive")
        {
            return !string.IsNullOrWhiteSpace(value.Name) && value.Name.Trim().Length <= 120 &&
                ValidGoogleDriveId(string.IsNullOrWhiteSpace(value.RootPrefix) ? "root" : value.RootPrefix.Trim()) &&
                value.AuthenticationMode == "OAuth2" && !string.IsNullOrWhiteSpace(value.SecretReference) &&
                string.IsNullOrWhiteSpace(value.AuthenticationHeader);
        }
        if (value.ProviderType != "ObjectCatalog" || string.IsNullOrWhiteSpace(value.Name) || value.Name.Trim().Length > 120 ||
            !Uri.TryCreate(value.CatalogUri, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps ||
            !string.IsNullOrEmpty(uri.UserInfo) || !string.IsNullOrEmpty(uri.Fragment) || !HostAllowed(uri.Host, allowedHosts) ||
            !ValidPrefix(value.RootPrefix) || value.AuthenticationMode is not ("None" or "Bearer" or "Header")) return false;
        if (value.AuthenticationMode == "None" && (value.SecretReference is not null || value.AuthenticationHeader is not null)) return false;
        if (value.AuthenticationMode != "None" && string.IsNullOrWhiteSpace(value.SecretReference)) return false;
        if (value.AuthenticationMode == "Header" && (string.IsNullOrWhiteSpace(value.AuthenticationHeader) ||
            !value.AuthenticationHeader.All(character => char.IsLetterOrDigit(character) || character == '-'))) return false;
        return true;
    }

    private static bool ValidGoogleDriveId(string value) => value.Length is > 0 and <= 256 &&
        value.All(character => char.IsLetterOrDigit(character) || character is '-' or '_');
    private static bool SupportedGoogleMediaType(string value) => value is "application/pdf" or "image/jpeg" or "image/png" or "image/tiff";

    private static bool ValidCatalogItem(ObjectCatalogItem item, IReadOnlyList<string> hosts) =>
        !string.IsNullOrWhiteSpace(item.Key) && item.Key.Length <= 1000 && !string.IsNullOrWhiteSpace(item.Name) &&
        item.Name.Length <= 512 && item.SizeBytes is > 0 and <= 67108864 &&
        item.MediaType is "application/pdf" or "image/jpeg" or "image/png" or "image/tiff" &&
        Uri.TryCreate(item.DownloadUri, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps &&
        string.IsNullOrEmpty(uri.UserInfo) && string.IsNullOrEmpty(uri.Fragment) && HostAllowed(uri.Host, hosts) &&
        (item.Sha256 is null || System.Text.RegularExpressions.Regex.IsMatch(item.Sha256, "^[a-fA-F0-9]{64}$"));

    private static bool HostAllowed(string host, IReadOnlyList<string> patterns) => patterns.Any(pattern =>
        pattern.StartsWith("*.", StringComparison.Ordinal) ? host.EndsWith(pattern[1..], StringComparison.OrdinalIgnoreCase) && host.Length > pattern.Length - 1
        : host.Equals(pattern, StringComparison.OrdinalIgnoreCase));
    private static bool ValidPrefix(string? prefix) => prefix is null || prefix.Length <= 1000 && !prefix.Contains('\0') &&
        !prefix.Replace('\\', '/').Split('/').Any(segment => segment == "..");
    private static string JoinPrefix(string root, string? prefix) => string.Join('/', new[] { root.Trim('/'), (prefix ?? string.Empty).Trim('/') }.Where(value => value.Length > 0));
    private static Uri AppendQuery(Uri baseUri, string prefix, string? cursor, int limit)
    {
        var separator = string.IsNullOrEmpty(baseUri.Query) ? "?" : "&";
        return new Uri(baseUri + separator + $"prefix={Uri.EscapeDataString(prefix)}&cursor={Uri.EscapeDataString(cursor ?? string.Empty)}&limit={limit}");
    }

    internal sealed record SaveConnectorRequest(string Name, string ProviderType, string CatalogUri, string? RootPrefix,
        string AuthenticationMode, string? AuthenticationHeader, string? SecretReference,
        Guid? DefaultCaptureProfileId, bool IsEnabled, long? ExpectedRowVersion);
    internal sealed record SaveWatchRequest(Guid ConnectorId, string Name, string? Prefix,
        Guid CaptureProfileId, int IntervalMinutes, bool IsEnabled, long? ExpectedRowVersion);
    internal sealed record ObjectCatalogItem(string Key, string Name, long SizeBytes, string MediaType,
        DateTimeOffset? UpdatedAt, string DownloadUri, string? Sha256 = null);
    internal sealed record ObjectCatalogPage(IReadOnlyList<ObjectCatalogItem> Items, string? NextCursor);
    private sealed record GoogleDriveFile(string Id, string Name, string MimeType, string? Size = null,
        DateTimeOffset? ModifiedTime = null, string? Md5Checksum = null, GoogleDriveCapabilities? Capabilities = null);
    private sealed record GoogleDriveCapabilities(bool CanDownload);
    private sealed record GoogleDriveFilePage(IReadOnlyList<GoogleDriveFile>? Files, string? NextPageToken);
}
