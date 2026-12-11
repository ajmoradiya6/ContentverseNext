using System.Text.Json;

namespace Contentverse.Modules.Capture.Tests;

public sealed class CaptureAiProviderTests
{
    [Fact]
    public async Task Gemini_sends_all_pages_in_one_request_with_key_in_header_only()
    {
        var runtime = new CaptureAiRuntime("Gemini", true, "https://unused.example/", "gemini-3.8-flash", 180, "test-secret");
        using var request = CaptureAiProviderProtocol.CreateRequest(runtime, "all configured fields", [new("image/png", [1,2]), new("image/jpeg", [3,4])], 2048);
        Assert.Equal("generativelanguage.googleapis.com", request.RequestUri!.Host);
        Assert.DoesNotContain("test-secret", request.RequestUri.ToString());
        Assert.Equal("test-secret", request.Headers.GetValues("x-goog-api-key").Single());
        using var payload = JsonDocument.Parse(await request.Content!.ReadAsStringAsync());
        var parts = payload.RootElement.GetProperty("contents")[0].GetProperty("parts");
        Assert.Equal(3, parts.GetArrayLength());
        Assert.Equal("all configured fields", parts[0].GetProperty("text").GetString());
        Assert.Equal("application/json", payload.RootElement.GetProperty("generationConfig").GetProperty("responseMimeType").GetString());
    }

    [Fact]
    public async Task Local_retains_openai_compatible_image_request_and_authentication()
    {
        using var request = CaptureAiProviderProtocol.CreateRequest(new("Local", true, "http://127.0.0.1:8000", "local-model", 6000, "local-secret"), "prompt", [new("image/png", [1])], 2048);
        Assert.Equal("http://127.0.0.1:8000/v1/chat/completions", request.RequestUri!.ToString());
        Assert.Equal("Bearer", request.Headers.Authorization!.Scheme);
        using var payload = JsonDocument.Parse(await request.Content!.ReadAsStringAsync());
        Assert.Equal("local-model", payload.RootElement.GetProperty("model").GetString());
        Assert.Equal(2, payload.RootElement.GetProperty("messages")[1].GetProperty("content").GetArrayLength());
    }

    [Fact]
    public void Gemini_keeps_only_final_json_and_excludes_thought_parts()
    {
        var result = CaptureAiProviderProtocol.ParseResponse("Gemini", """{"candidates":[{"finishReason":"STOP","content":{"parts":[{"thought":true,"text":"private analysis"},{"text":"{\"values\":{\"date\":\"2026-08-11\"},\"confidence\":0.9}"}]}}]}""");
        Assert.DoesNotContain("private analysis", result);
        using var json = JsonDocument.Parse(result);
        Assert.Equal("2026-08-11", json.RootElement.GetProperty("values").GetProperty("date").GetString());
    }

    [Theory]
    [InlineData("MAX_TOKENS")]
    [InlineData("SAFETY")]
    public void Incomplete_or_blocked_Gemini_responses_cannot_be_applied(string reason)
    {
        var json = JsonSerializer.Serialize(new { candidates = new[] { new { finishReason = reason, content = new { parts = new[] { new { text = "{}" } } } } } });
        Assert.Throws<InvalidDataException>(() => CaptureAiProviderProtocol.ParseResponse("Gemini", json));
    }

    [Theory]
    [InlineData("ftp://localhost")]
    [InlineData("http://user:password@localhost")]
    [InlineData("http://localhost?key=secret")]
    [InlineData("http://localhost#fragment")]
    public void Invalid_local_endpoints_are_rejected(string endpoint) => Assert.Throws<ArgumentException>(() => CaptureAiProviderProtocol.Validate(Settings() with { LocalEndpoint = endpoint }));

    [Fact]
    public void Gemini_model_cannot_change_the_destination_host() => Assert.Throws<ArgumentException>(() => CaptureAiProviderProtocol.Validate(Settings() with { GeminiModel = "../other?key=secret" }));

    private static CaptureAiProviderSettings Settings() => new("Local", true, "http://127.0.0.1:8000", "local", 6000, "gemini-3.8-flash", 180, null, null);
}
