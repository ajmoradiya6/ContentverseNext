using System.Net.Http.Headers;
using System.Text.Json;
using Contentverse.Modules.Capture;
using Contentverse.Modules.Licensing;
using Contentverse.Platform.Time;

namespace Contentverse.Api;

internal static partial class VendorAdministrationEndpoints
{
    private static void MapCaptureAiProviderEndpoints(RouteGroupBuilder group, IConfiguration configuration)
    {
        group.MapGet("/ai-provider", async (HttpContext context, IVendorUserRepository users, ISystemClock clock,
            ICaptureAiProviderRepository providers, ICaptureAiSecretProtector secrets, CancellationToken ct) =>
        {
            var access = await ResolveAccessAsync(context.User, configuration, users, clock.UtcNow, ct);
            if (access is null || !access.Permissions.Contains("vendor.ai.manage")) return Forbidden();
            return Results.Ok(ProviderView(await providers.ReadAsync(ct) ?? DefaultAiProvider(configuration, secrets)));
        });
        group.MapPut("/ai-provider", async (SaveAiProvider request, HttpContext context, IVendorUserRepository users,
            IVendorAdministrationRepository audit, ISystemClock clock, ICaptureAiProviderRepository providers,
            ICaptureAiSecretProtector secrets, CancellationToken ct) =>
        {
            var access = await ResolveAccessAsync(context.User, configuration, users, clock.UtcNow, ct);
            if (access is null || !access.Permissions.Contains("vendor.ai.manage")) return Forbidden();
            try
            {
                var previous = await providers.ReadAsync(ct) ?? DefaultAiProvider(configuration, secrets);
                var value = MergeProvider(request, previous, secrets);
                var saved = await providers.SaveAsync(value, access.Subject, ct);
                await AuditAsync(audit, access, "CaptureAiProviderUpdated", null, context, clock.UtcNow, ct);
                return Results.Ok(ProviderView(saved));
            }
            catch (ArgumentException exception) { return Results.BadRequest(new { error = "AiProviderInvalid", message = exception.Message }); }
            catch (InvalidOperationException exception) { return Results.Conflict(new { error = "AiProviderConflict", message = exception.Message }); }
        });
        group.MapPost("/ai-provider/test", async (SaveAiProvider request, HttpContext context, IVendorUserRepository users,
            ISystemClock clock, ICaptureAiProviderRepository providers, ICaptureAiSecretProtector secrets,
            IHttpClientFactory clients, CancellationToken ct) =>
        {
            var access = await ResolveAccessAsync(context.User, configuration, users, clock.UtcNow, ct);
            if (access is null || !access.Permissions.Contains("vendor.ai.manage")) return Forbidden();
            try
            {
                var value = MergeProvider(request, await providers.ReadAsync(ct) ?? DefaultAiProvider(configuration, secrets), secrets);
                var gemini = value.Provider == "Gemini";
                var key = value.ProtectedKey();
                var model = value.ModelId();
                using var probe = new HttpRequestMessage(HttpMethod.Get, gemini
                    ? CaptureAiProviderProtocol.GeminiEndpoint + "models/" + Uri.EscapeDataString(model)
                    : value.Endpoint().TrimEnd('/') + "/v1/models");
                if (key is not null)
                {
                    if (gemini) probe.Headers.Add("x-goog-api-key", secrets.Unprotect(key));
                    else probe.Headers.Authorization = new AuthenticationHeaderValue("Bearer", secrets.Unprotect(key));
                }
                using var response = await clients.CreateClient("CaptureAiProviderTest").SendAsync(probe, HttpCompletionOption.ResponseHeadersRead, ct);
                if (!response.IsSuccessStatusCode) return Results.Ok(new { success = false, message = $"Provider returned HTTP {(int)response.StatusCode}. Check the endpoint, API key, model, and account access." });
                var body = await Contentverse.Modules.Configuration.ExternalHttpContentReader.ReadAsStringAsync(response.Content, 1024 * 1024, ct);
                if (body is null) return Results.Ok(new { success = false, message = "Provider returned an oversized model response." });
                using var result = JsonDocument.Parse(body);
                var found = gemini
                    ? result.RootElement.TryGetProperty("supportedGenerationMethods", out var methods) && methods.EnumerateArray().Any(method => method.GetString() == "generateContent")
                    : result.RootElement.GetProperty("data").EnumerateArray().Any(item => item.GetProperty("id").GetString() == model);
                return Results.Ok(new { success = found, message = found ? "Connection and model access verified. No document was sent. Extraction accuracy and quota have not been tested." : "The requested model was not available for generation." });
            }
            catch (ArgumentException exception) { return Results.BadRequest(new { error = "AiProviderInvalid", message = exception.Message }); }
            catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException)
            { return Results.Ok(new { success = false, message = "Could not verify the provider. Check that it is reachable and the configuration is correct." }); }
        });
    }

    private static CaptureAiProviderSettings DefaultAiProvider(IConfiguration configuration, ICaptureAiSecretProtector secrets) => new(
        "Local", configuration.GetValue("CaptureAI:Enabled", false), configuration["CaptureAI:Endpoint"] ?? "http://127.0.0.1:8000",
        configuration["CaptureAI:ModelId"] ?? "Qwen/Qwen3-VL-8B-Instruct", configuration.GetValue("CaptureAI:TimeoutSeconds", 6000),
        "gemini-3.8-flash", 180, string.IsNullOrWhiteSpace(configuration["CaptureAI:ApiKey"]) ? null : secrets.Protect(configuration["CaptureAI:ApiKey"]!), null);

    private static CaptureAiProviderSettings MergeProvider(SaveAiProvider request, CaptureAiProviderSettings previous, ICaptureAiSecretProtector secrets)
    {
        if ((request.LocalApiKey?.Length ?? 0) > 4096 || (request.GeminiApiKey?.Length ?? 0) > 4096 || (request.GroqApiKey?.Length ?? 0) > 4096 ||
            (request.LocalApiKey?.Any(char.IsControl) ?? false) || (request.GeminiApiKey?.Any(char.IsControl) ?? false) || (request.GroqApiKey?.Any(char.IsControl) ?? false))
            throw new ArgumentException("API key contains invalid characters or is too long.");
        var localEndpoint = (request.LocalEndpoint ?? "").Trim().TrimEnd('/');
        var localKey = request.ClearLocalKey ? null : previous.LocalProtectedKey;
        // Never forward a previously stored credential to a newly selected endpoint.
        if (!string.Equals(localEndpoint, previous.LocalEndpoint.TrimEnd('/'), StringComparison.OrdinalIgnoreCase)) localKey = null;
        if (!string.IsNullOrWhiteSpace(request.LocalApiKey)) localKey = secrets.Protect(request.LocalApiKey.Trim());
        var geminiKey = request.ClearGeminiKey ? null : previous.GeminiProtectedKey;
        if (!string.IsNullOrWhiteSpace(request.GeminiApiKey)) geminiKey = secrets.Protect(request.GeminiApiKey.Trim());
        var groqKey = request.ClearGroqKey ? null : previous.GroqProtectedKey;
        if (!string.IsNullOrWhiteSpace(request.GroqApiKey)) groqKey = secrets.Protect(request.GroqApiKey.Trim());
        var value = new CaptureAiProviderSettings(request.Provider, request.Enabled, localEndpoint, (request.LocalModel ?? "").Trim(),
            request.LocalTimeoutSeconds, (request.GeminiModel ?? "").Trim(), request.GeminiTimeoutSeconds, localKey, geminiKey, request.Version, (request.GroqModel ?? previous.GroqModel).Trim(), request.GroqTimeoutSeconds ?? previous.GroqTimeoutSeconds, groqKey);
        CaptureAiProviderProtocol.Validate(value);
        if (value.Provider == "Gemini" && value.GeminiProtectedKey is null) throw new ArgumentException("Enter a Gemini API key before selecting Gemini.");
        if (value.Provider == "Groq" && value.GroqProtectedKey is null) throw new ArgumentException("Enter a Groq API key before selecting Groq.");
        return value;
    }

    private static object ProviderView(CaptureAiProviderSettings value) => new {
        value.Provider, value.Enabled, value.LocalEndpoint, value.LocalModel, value.LocalTimeoutSeconds,
        value.GeminiModel, value.GeminiTimeoutSeconds, value.GroqModel, value.GroqTimeoutSeconds, value.Version,
        hasLocalKey = value.LocalProtectedKey is not null, hasGeminiKey = value.GeminiProtectedKey is not null, hasGroqKey = value.GroqProtectedKey is not null
    };

    private sealed record SaveAiProvider(string Provider, bool Enabled, string LocalEndpoint, string LocalModel,
        int LocalTimeoutSeconds, string GeminiModel, int GeminiTimeoutSeconds, string? LocalApiKey,
        string? GeminiApiKey, bool ClearLocalKey, bool ClearGeminiKey, int Version, string? GroqModel = null, int? GroqTimeoutSeconds = null, string? GroqApiKey = null, bool ClearGroqKey = false);
}
