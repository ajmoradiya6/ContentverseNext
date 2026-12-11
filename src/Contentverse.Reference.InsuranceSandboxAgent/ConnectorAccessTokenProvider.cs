using System.Text.Json;
using System.Text.Json.Serialization;
using Contentverse.Modules.Configuration;

namespace Contentverse.Reference.InsuranceSandboxAgent;

public interface IConnectorAccessTokenProvider
{
    ValueTask<string> GetAccessTokenAsync(CancellationToken cancellationToken = default);
    void Invalidate();
}

public sealed class StaticConnectorAccessTokenProvider(string accessToken)
    : IConnectorAccessTokenProvider
{
    public ValueTask<string> GetAccessTokenAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult(accessToken);
    }

    public void Invalidate() { }
}

public sealed class OAuthClientCredentialsAccessTokenProvider(
    IHttpClientFactory clients,
    ReferenceInsuranceSandboxAgentOptions options) : IConnectorAccessTokenProvider, IDisposable
{
    public const string HttpClientName = "ReferenceInsuranceSandboxOAuth";
    private readonly SemaphoreSlim _refresh = new(1, 1);
    private string? _accessToken;
    private DateTimeOffset _refreshAt;

    public async ValueTask<string> GetAccessTokenAsync(
        CancellationToken cancellationToken = default)
    {
        if (_accessToken is { Length: > 0 } current && _refreshAt > DateTimeOffset.UtcNow)
            return current;
        await _refresh.WaitAsync(cancellationToken);
        try
        {
            if (_accessToken is { Length: > 0 } cached && _refreshAt > DateTimeOffset.UtcNow)
                return cached;
            using var request = new HttpRequestMessage(HttpMethod.Post, options.TokenEndpoint)
            {
                Content = new FormUrlEncodedContent(TokenFields())
            };
            using var response = await clients.CreateClient(HttpClientName).SendAsync(
                request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            response.EnsureSuccessStatusCode();
            var body = await ExternalHttpContentReader.ReadAsStringAsync(response.Content,
                ExternalHttpContentReader.OAuthBodyLimitBytes, cancellationToken)
                ?? throw new HttpRequestException("OAuth token response exceeded the configured size limit.");
            TokenResponse token;
            try
            {
                token = JsonSerializer.Deserialize<TokenResponse>(body)
                    ?? throw new HttpRequestException("OAuth token response was empty.");
            }
            catch (JsonException exception)
            {
                throw new HttpRequestException("OAuth token response was invalid.", exception);
            }
            if (string.IsNullOrWhiteSpace(token.AccessToken) || token.ExpiresIn is < 30 or > 86_400)
                throw new HttpRequestException("OAuth token response was invalid.");
            _accessToken = token.AccessToken;
            _refreshAt = DateTimeOffset.UtcNow.AddSeconds(Math.Max(15, token.ExpiresIn - 60));
            return _accessToken;
        }
        finally
        {
            _refresh.Release();
        }
    }

    public void Invalidate() => _refreshAt = DateTimeOffset.MinValue;

    private Dictionary<string, string> TokenFields()
    {
        var values = new Dictionary<string, string>
        {
            ["grant_type"] = "client_credentials",
            ["client_id"] = options.ClientId!,
            ["client_secret"] = options.ClientSecret!
        };
        if (options.Scope is { Length: > 0 }) values["scope"] = options.Scope;
        return values;
    }

    public void Dispose() => _refresh.Dispose();

    private sealed record TokenResponse(
        [property: JsonPropertyName("access_token")] string AccessToken,
        [property: JsonPropertyName("expires_in")] int ExpiresIn,
        [property: JsonPropertyName("token_type")] string? TokenType);
}
