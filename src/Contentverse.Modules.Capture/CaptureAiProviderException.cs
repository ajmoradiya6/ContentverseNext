using System.Net;

namespace Contentverse.Modules.Capture;

// Only application-owned text reaches users or logs; provider bodies can contain sensitive input.
public sealed class CaptureAiProviderException : HttpRequestException
{
    public string ErrorCode { get; }

    private CaptureAiProviderException(string code, string message, HttpStatusCode? status = null)
        : base(message, null, status) => ErrorCode = code;

    public static CaptureAiProviderException FromHttp(string provider, HttpStatusCode status, TimeSpan? retryAfter = null)
    {
        var name = provider == "Gemini" ? "Gemini" : provider == "Groq" ? "Groq" : "The local AI provider";
        var (code, detail) = (int)status switch
        {
            400 or 422 => ("AiProviderRequestRejected", "rejected the extraction request. Ask your administrator to check the model and request settings."),
            401 => ("AiProviderAuthenticationFailed", "rejected authentication. Ask your administrator to check the saved API key."),
            403 => ("AiProviderAccessDenied", "denied access. Ask your administrator to check API key restrictions, project permissions, and model access."),
            404 => ("AiProviderModelNotFound", "could not find the configured model or endpoint. Ask your administrator to check the AI settings."),
            408 or 504 => ("AiProviderTimeout", "timed out. Try again later; ask your administrator to check the service if this continues."),
            413 => ("AiProviderRequestTooLarge", "rejected the request because it is too large. Select fewer pages and try again."),
            429 => ("AiProviderRateLimited", "reported a rate limit or exhausted quota. Wait before retrying; ask your administrator to check usage and quota if this continues."),
            >= 500 and <= 599 => ("AiProviderServerError", "returned a server error. Try again later."),
            _ => ("AiProviderRequestFailed", "could not complete the request. Ask your administrator to check the AI provider settings.")
        };
        var wait = retryAfter is { TotalSeconds: > 0 and <= 86400 }
            ? $" Provider retry guidance: wait at least {Math.Ceiling(retryAfter.Value.TotalSeconds):0} seconds." : "";
        return new(code, $"{name} {detail} (HTTP {(int)status}).{wait}", status);
    }

    public static CaptureAiProviderException PageLimit(int limit) => new("AiProviderImageLimitExceeded", $"Groq supports up to {limit} page images per request for this model. Select fewer pages or another provider.");

    public static CaptureAiProviderException Connection(string provider) => new("AiProviderConnectionFailed",
        $"{(provider == "Gemini" ? "Gemini" : provider == "Groq" ? "Groq" : "The local AI provider")} could not be reached. Ask your administrator to check the network and AI service, then retry.");

    public static CaptureAiProviderException Timeout(string provider, int seconds) => new("AiProviderTimeout",
        $"{(provider == "Gemini" ? "Gemini" : provider == "Groq" ? "Groq" : "The local AI provider")} did not finish within the configured timeout ({seconds} seconds). Retry later or ask your administrator to increase the timeout.");
}
