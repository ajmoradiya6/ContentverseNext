using Contentverse.Modules.Configuration;

namespace Contentverse.Worker.Integration;

internal static class IntegrationResponseBody
{
    public static async ValueTask<string> RequiredAsync(
        HttpResponseMessage response,
        int maximumBytes,
        string operation,
        CancellationToken cancellationToken)
    {
        var body = await ExternalHttpContentReader.ReadAsStringAsync(
            response.Content, maximumBytes, cancellationToken);
        return body ?? throw new HttpRequestException(
            $"The {operation} response exceeded the configured size limit or declared an unsupported encoding.");
    }
}
