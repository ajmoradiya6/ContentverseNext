using System.Net;
using Contentverse.Modules.Capture;

namespace Contentverse.Modules.Capture.Tests;

public sealed class CaptureAiProviderErrorTests
{
    [Theory]
    [InlineData(400, "AiProviderRequestRejected")]
    [InlineData(401, "AiProviderAuthenticationFailed")]
    [InlineData(403, "AiProviderAccessDenied")]
    [InlineData(404, "AiProviderModelNotFound")]
    [InlineData(408, "AiProviderTimeout")]
    [InlineData(413, "AiProviderRequestTooLarge")]
    [InlineData(429, "AiProviderRateLimited")]
    [InlineData(500, "AiProviderServerError")]
    [InlineData(503, "AiProviderServerError")]
    [InlineData(504, "AiProviderTimeout")]
    [InlineData(418, "AiProviderRequestFailed")]
    public void Http_failures_preserve_status_and_actionable_safe_message(int status, string code)
    {
        var error = CaptureAiProviderException.FromHttp("Gemini", (HttpStatusCode)status);
        Assert.Equal(code, error.ErrorCode);
        Assert.Equal((HttpStatusCode)status, error.StatusCode);
        Assert.Contains("Gemini", error.Message);
        Assert.Contains($"HTTP {status}", error.Message);
    }

    [Fact]
    public void Rate_limit_does_not_claim_quota_is_definitely_exhausted_and_preserves_retry_guidance()
    {
        var error = CaptureAiProviderException.FromHttp("Gemini", HttpStatusCode.TooManyRequests, TimeSpan.FromSeconds(60));
        Assert.Contains("rate limit or exhausted quota", error.Message);
        Assert.Contains("at least 60 seconds", error.Message);
    }

    [Fact]
    public void Connection_and_timeout_are_distinct_and_provider_input_is_not_echoed()
    {
        var connection = CaptureAiProviderException.Connection("http://user:secret@host");
        Assert.Equal("AiProviderConnectionFailed", connection.ErrorCode);
        Assert.Null(connection.StatusCode);
        Assert.DoesNotContain("secret", connection.Message);
        Assert.Contains("local AI provider", connection.Message);
        var timeout = CaptureAiProviderException.Timeout("Gemini", 180);
        Assert.Equal("AiProviderTimeout", timeout.ErrorCode);
        Assert.Contains("180 seconds", timeout.Message);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(86401)]
    public void Invalid_retry_guidance_is_omitted(int seconds)
    {
        Assert.DoesNotContain("retry guidance", CaptureAiProviderException.FromHttp("Gemini", HttpStatusCode.ServiceUnavailable, TimeSpan.FromSeconds(seconds)).Message);
    }
}
