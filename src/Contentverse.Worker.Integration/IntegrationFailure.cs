using System.Security.Cryptography;
using System.Text.Json;

namespace Contentverse.Worker.Integration;

internal static class IntegrationFailure
{
    public static string SafeDetail(string operation, Exception exception) => exception switch
    {
        TaskCanceledException => $"{operation} timed out.",
        HttpRequestException => $"{operation} provider request failed.",
        JsonException => $"{operation} provider response was invalid.",
        CryptographicException => $"{operation} credential could not be used.",
        ArgumentException => $"{operation} configuration or input was invalid.",
        _ => $"{operation} failed."
    };

    public static string ErrorType(Exception exception) => exception.GetType().Name;
}
