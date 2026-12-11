using System.Text.Json;
using System.Net;

namespace Contentverse.Modules.Capture.Tests;

public sealed class CaptureGroqProviderTests
{
    [Fact]
    public async Task Groq_uses_only_its_fixed_host_and_sends_all_fields_and_images_together()
    {
        using var request = CaptureAiProviderProtocol.CreateRequest(
            new("Groq", true, "https://untrusted.example", "qwen/qwen3.8-27b", 180, "groq-test-secret"),
            "Extract all five fields together", [new("image/png", [1]), new("image/jpeg", [2])], 2048);
        Assert.Equal("https://api.groq.com/openai/v1/chat/completions", request.RequestUri!.ToString());
        Assert.Equal("Bearer", request.Headers.Authorization!.Scheme);
        Assert.Equal("groq-test-secret", request.Headers.Authorization.Parameter);
        var body = await request.Content!.ReadAsStringAsync();
        Assert.DoesNotContain("groq-test-secret", body);
        using var json = JsonDocument.Parse(body);
        Assert.Equal("qwen/qwen3.8-27b", json.RootElement.GetProperty("model").GetString());
        Assert.Equal(3, json.RootElement.GetProperty("messages")[1].GetProperty("content").GetArrayLength());
        Assert.Equal("json_object", json.RootElement.GetProperty("response_format").GetProperty("type").GetString());
    }

    [Theory]
    [InlineData("qwen/qwen3.8-27b", 3)]
    [InlineData("qwen/qwen3.6-27b", 5)]
    public void Groq_rejects_extra_pages_instead_of_silently_dropping_them(string model, int limit)
    {
        var runtime = new CaptureAiRuntime("Groq", true, "ignored", model, 180, "test");
        var images = Enumerable.Range(0, limit).Select(_ => new CaptureAiImageData("image/png", [1])).ToArray();
        using var valid = CaptureAiProviderProtocol.CreateRequest(runtime, "fields", images, 2048);
        var failure = Assert.Throws<CaptureAiProviderException>(() => CaptureAiProviderProtocol.CreateRequest(runtime, "fields", [..images, images[0]], 2048));
        Assert.Equal("AiProviderImageLimitExceeded", failure.ErrorCode);
        Assert.Contains($"{limit} page images", failure.Message);
    }

    [Fact]
    public void Legacy_saved_settings_receive_defaults_without_changing_provider_or_keys()
    {
        var settings = JsonSerializer.Deserialize<CaptureAiProviderSettings>("""{"Provider":"Gemini","Enabled":true,"LocalEndpoint":"http://localhost:8000","LocalModel":"local","LocalTimeoutSeconds":6000,"GeminiModel":"gemini-3.8-flash","GeminiTimeoutSeconds":180,"LocalProtectedKey":"local-secret","GeminiProtectedKey":"gemini-secret","Version":2}""")!;
        CaptureAiProviderProtocol.Validate(settings);
        Assert.Equal("qwen/qwen3.8-27b", settings.GroqModel);
        Assert.Equal(180, settings.GroqTimeoutSeconds);
        Assert.Null(settings.GroqProtectedKey);
        Assert.Equal("gemini-secret", settings.ProtectedKey());
        var groq = settings with { Provider = "Groq", GroqProtectedKey = "groq-secret", GroqTimeoutSeconds = 300 };
        Assert.Equal("groq-secret", groq.ProtectedKey());
        Assert.Equal(CaptureAiProviderProtocol.GroqEndpoint, groq.Endpoint());
        Assert.Equal("qwen/qwen3.8-27b", groq.ModelId());
        Assert.Equal(300, groq.TimeoutSeconds());
        var restored = JsonSerializer.Deserialize<CaptureAiProviderSettings>(JsonSerializer.Serialize(groq))!;
        Assert.Equal("groq-secret", restored.GroqProtectedKey);
        Assert.Equal("gemini-secret", restored.GeminiProtectedKey);
    }

    [Fact]
    public void Groq_requires_key_and_known_vision_model()
    {
        var runtime = new CaptureAiRuntime("Groq", true, "ignored", "qwen/qwen3.8-27b", 180, null);
        Assert.Throws<InvalidOperationException>(() => CaptureAiProviderProtocol.CreateRequest(runtime, "fields", [], 2048));
        Assert.Throws<ArgumentException>(() => CaptureAiProviderProtocol.CreateRequest(runtime with { ApiKey = "test", ModelId = "text-only-model" }, "fields", [], 2048));
    }

    [Fact]
    public void Groq_parses_final_content_and_rejects_incomplete_results()
    {
        var response = """{"choices":[{"finish_reason":"stop","message":{"reasoning":"private reasoning","content":"{\"values\":{\"date\":\"2026-08-11\"},\"confidence\":0.9}"}}]}""";
        var json = CaptureAiProviderProtocol.ParseResponse("Groq", response);
        Assert.DoesNotContain("private reasoning", json);
        Assert.Contains("2026-08-11", json);
        Assert.Throws<InvalidDataException>(() => CaptureAiProviderProtocol.ParseResponse("Groq", response.Replace("stop", "length")));
        Assert.StartsWith("Groq", CaptureAiProviderException.FromHttp("Groq", HttpStatusCode.TooManyRequests).Message);
    }
}
