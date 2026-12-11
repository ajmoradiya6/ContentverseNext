using System.Text.Json.Nodes;

namespace Contentverse.Modules.Configuration;

public interface IQuickBooksTokenProvider
{
    ValueTask<string> GetAccessTokenAsync(string tenantId, string secretReference, HttpClient client, CancellationToken ct = default);
}

public static class QuickBooksTokenRefresh
{
    public static async ValueTask<string> RefreshAsync(string stored, HttpClient client, CancellationToken ct)
    {
        var credential = QuickBooksOAuthCredential.Parse(stored);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        using var request = new HttpRequestMessage(HttpMethod.Post, "https://oauth.platform.intuit.com/oauth2/v1/tokens/bearer");
        request.Headers.Authorization = new("Basic", Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes($"{credential.ClientId}:{credential.ClientSecret}")));
        request.Headers.Accept.Add(new("application/json"));
        request.Content = new FormUrlEncodedContent(new Dictionary<string, string> { ["grant_type"] = "refresh_token", ["refresh_token"] = credential.RefreshToken });
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        if (!response.IsSuccessStatusCode) throw new InvalidOperationException("QuickBooks credential renewal needs attention. Reauthorize the connection before retrying.");
        var body = await ExternalHttpContentReader.ReadAsStringAsync(response.Content, ExternalHttpContentReader.OAuthBodyLimitBytes, timeout.Token);
        if (body is null) throw new InvalidOperationException("QuickBooks credential response exceeded the size limit.");
        var result = JsonNode.Parse(body) as JsonObject ?? throw new InvalidOperationException("QuickBooks credential response is invalid.");
        var access = result["access_token"]?.GetValue<string>();
        var refresh = result["refresh_token"]?.GetValue<string>();
        var expires = result["expires_in"]?.GetValue<int>() ?? 0;
        if (string.IsNullOrWhiteSpace(access) || access.Length > 16384 || string.IsNullOrWhiteSpace(refresh) || refresh.Length > 8192 || expires <= 60 || expires > 86400)
            throw new InvalidOperationException("QuickBooks credential response is incomplete.");
        var updated = JsonNode.Parse(stored)!.AsObject();
        updated["refreshToken"] = refresh;
        updated["_quickBooksAccessToken"] = access;
        updated["_quickBooksAccessExpiresAt"] = DateTimeOffset.UtcNow.AddSeconds(expires - 60);
        return updated.ToJsonString();
    }

    public static string? CachedAccessToken(string stored)
    {
        var value = JsonNode.Parse(stored)!.AsObject();
        return value["_quickBooksAccessExpiresAt"] is JsonValue expiry
            && expiry.TryGetValue<DateTimeOffset>(out var expires) && expires > DateTimeOffset.UtcNow
            && value["_quickBooksAccessToken"] is JsonValue token && token.TryGetValue<string>(out var text)
            && !string.IsNullOrWhiteSpace(text) ? text : null;
    }
}
