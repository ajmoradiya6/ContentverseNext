using System.Text.Json;
using Contentverse.Api.Infrastructure;
using Contentverse.Modules.Workflows;

namespace Contentverse.Api;

internal static class WorkflowIntegrationCallbackEndpoints
{
    private const int MaximumBodyBytes = 65_536;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public static void MapWorkflowIntegrationCallbackEndpoints(this WebApplication app)
    {
        var callbacks = app.MapGroup("/api/public/workflow-integration-callbacks")
            .RequireRateLimiting(FormPublicRateLimiting.PolicyName);
        callbacks.MapPost("/{capability}", async (
            string capability,
            HttpRequest request,
            IWorkflowIntegrationJobQueue queue,
            CancellationToken cancellationToken) =>
        {
            if (request.ContentType is null
                || !request.ContentType.StartsWith("application/json", StringComparison.OrdinalIgnoreCase))
                return Results.Json(new { error = "CallbackMediaTypeInvalid" },
                    statusCode: StatusCodes.Status415UnsupportedMediaType);
            if (request.ContentLength is > MaximumBodyBytes)
                return Results.Json(new { error = "CallbackTooLarge" },
                    statusCode: StatusCodes.Status413PayloadTooLarge);
            WorkflowIntegrationCallbackRequest? callback;
            try
            {
                callback = await ReadBoundedAsync(request, cancellationToken);
            }
            catch (JsonException)
            {
                return Results.BadRequest(new { error = "CallbackInvalid" });
            }
            catch (CallbackTooLargeException)
            {
                return Results.Json(new { error = "CallbackTooLarge" },
                    statusCode: StatusCodes.Status413PayloadTooLarge);
            }
            if (callback is null || callback.ErrorCode?.Length > 120
                || callback.ErrorMessage?.Length > 2_000
                || callback.ErrorCode is not null && !ValidErrorCode(callback.ErrorCode)
                || (!callback.Succeeded && string.IsNullOrWhiteSpace(callback.ErrorCode))
                || (callback.Response.HasValue
                    && callback.Response.Value.ValueKind != JsonValueKind.Object))
                return Results.BadRequest(new { error = "CallbackInvalid" });
            var responseJson = callback.Response?.GetRawText()
                ?? (callback.Succeeded ? "{}" : null);
            try
            {
                var completed = await queue.CompleteCallbackAsync(capability, callback.Succeeded,
                    responseJson, callback.ErrorCode, callback.ErrorMessage, cancellationToken);
                return completed ? Results.Ok(new { status = "Accepted" }) : Results.NotFound();
            }
            catch (UnifiedDocumentWorkflowValidationException)
            {
                return Results.NotFound();
            }
            catch (ArgumentException)
            {
                return Results.BadRequest(new { error = "CallbackInvalid" });
            }
        });
    }

    private static async ValueTask<WorkflowIntegrationCallbackRequest?> ReadBoundedAsync(
        HttpRequest request, CancellationToken cancellationToken)
    {
        using var buffer = new MemoryStream();
        var bytes = new byte[8_192];
        while (true)
        {
            var read = await request.Body.ReadAsync(bytes, cancellationToken);
            if (read == 0) break;
            if (buffer.Length + read > MaximumBodyBytes)
                throw new CallbackTooLargeException();
            await buffer.WriteAsync(bytes.AsMemory(0, read), cancellationToken);
        }
        buffer.Position = 0;
        return await JsonSerializer.DeserializeAsync<WorkflowIntegrationCallbackRequest>(
            buffer, JsonOptions, cancellationToken);
    }

    private static bool ValidErrorCode(string value)
    {
        var code = value.Trim();
        return code.Length is > 0 and <= 120
            && char.IsAsciiLetter(code[0])
            && code.All(character => char.IsAsciiLetterOrDigit(character)
                || character is '-' or '_' or '.');
    }

    private sealed record WorkflowIntegrationCallbackRequest(
        bool Succeeded,
        JsonElement? Response,
        string? ErrorCode,
        string? ErrorMessage);
    private sealed class CallbackTooLargeException : InvalidOperationException { }
}
