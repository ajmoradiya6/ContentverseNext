using System.Security.Cryptography;
using System.Text;
using Contentverse.Modules.Audit;
using Contentverse.Modules.Configuration;
using Contentverse.Modules.Notifications;
using Contentverse.Modules.Repository;
using Contentverse.Modules.Workflows;

namespace Contentverse.Api;

internal static class PowerAutomateEndpoints
{
    public static void MapPowerAutomateEndpoints(this WebApplication app)
    {
        app.MapPost("/api/integrations/power-automate/{tenantId}/{connectionId:guid}/actions/{action}", async (
            string tenantId, Guid connectionId, string action, PowerAutomateDocumentActionRequest body,
            HttpContext context, IIntegrationConnectionRepository connections, ISecretValueResolver secrets,
            IDocumentRepository documents, IWorkflowRuntimeRepository workflows, IAuditTrail audit,
            CancellationToken ct) =>
        {
            var connection = await connections.FindAsync(tenantId, connectionId, ct);
            if (connection is null || connection.ProviderCode != PowerAutomateSettings.ProviderCode ||
                connection.Status != IntegrationConnectionStatus.Active)
                return Results.NotFound();
            if (PowerAutomateSettings.Validate(connection.Settings, out var settings).Count > 0 || settings is null)
                return Results.Problem(statusCode: 503, title: "Power Automate connection is invalid.");
            var normalizedAction = action.Trim().ToLowerInvariant();
            if (!settings.EnabledActions.Contains(normalizedAction, StringComparer.OrdinalIgnoreCase))
                return Results.Json(new { error = "PowerAutomateActionDisabled" }, statusCode: StatusCodes.Status403Forbidden);

            var secretValue = connection.SecretReference is null ? null
                : await secrets.ResolveAsync(connection.TenantId, connection.SecretReference, ct);
            if (string.IsNullOrWhiteSpace(secretValue))
                return Results.Problem(statusCode: 503, title: "Power Automate credential is unavailable.");
            PowerAutomateCredential credential;
            try { credential = PowerAutomateCredential.Parse(secretValue); }
            catch (ArgumentException) { return Results.Problem(statusCode: 503, title: "Power Automate credential is invalid."); }
            if (!Authorized(context.Request, credential.ActionSecret))
            {
                await audit.AppendAsync(ActionEvent(connection, normalizedAction, body.DocumentId, false,
                    "Action authentication failed."), ct);
                return Results.Unauthorized();
            }
            if (body.DocumentId == Guid.Empty) return Results.BadRequest(new { error = "DocumentIdRequired" });
            var document = await documents.FindByIdAsync(connection.TenantId, body.DocumentId, ct);
            if (document is null) return Results.NotFound();

            IResult result;
            switch (normalizedAction)
            {
                case "get-document-status":
                {
                    var manifest = await documents.GetManifestAsync(connection.TenantId, body.DocumentId, null, ct);
                    result = Results.Ok(new
                    {
                        documentId = document.DocumentId, document.Name, document.Status, document.RoomId,
                        document.FolderId, document.DocumentTypeId, document.DocumentTypeCode,
                        document.DocumentTypeName, document.CurrentVersionId,
                        versionNumber = manifest?.Version.VersionNumber,
                        revisionNumber = manifest?.Version.RevisionNumber,
                        document.CreatedAt,
                        currentVersionCreatedAt = manifest?.Version.CreatedAt,
                        metadata = manifest?.Classification?.Metadata.ToDictionary(value => value.FieldKey,
                            value => value.ValueJson)
                    });
                    break;
                }
                case "create-document-link":
                    if (settings.ContentverseBaseUri is null)
                        return Results.BadRequest(new { error = "ContentverseBaseUrlRequired" });
                    result = Results.Ok(new { documentId = document.DocumentId,
                        url = $"{settings.ContentverseBaseUri}/documents/{document.DocumentId}" });
                    break;
                case "start-workflow":
                {
                    if (document.RoomId is not Guid roomId || document.DocumentTypeId is not Guid documentTypeId)
                        return Results.BadRequest(new { error = "DocumentClassificationRequired" });
                    var eligibility = await workflows.FindStartEligibilityAsync(connection.TenantId, document.DocumentId, ct);
                    if (eligibility is null) return Results.BadRequest(new { error = "WorkflowNotAssigned" });
                    if (eligibility.HasStarted)
                        return Results.Conflict(new { error = "WorkflowAlreadyStarted", eligibility.WorkflowInstanceId });
                    var instance = await workflows.StartForDocumentAsync(new(connection.TenantId, roomId,
                        document.DocumentId, document.Name, documentTypeId,
                        $"integration:power-automate:{connection.ConnectionId:N}", WorkflowStartSource.Manual), ct);
                    result = instance is null ? Results.BadRequest(new { error = "WorkflowStartUnavailable" }) : Results.Ok(instance);
                    break;
                }
                default:
                    return Results.BadRequest(new { error = "PowerAutomateActionUnsupported" });
            }

            await audit.AppendAsync(ActionEvent(connection, normalizedAction, body.DocumentId, true, null), ct);
            return result;
        }).DisableAntiforgery();
    }

    private static bool Authorized(HttpRequest request, string expected)
    {
        var header = request.Headers.Authorization.ToString();
        if (!header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) return false;
        var supplied = header[7..].Trim();
        var left = SHA256.HashData(Encoding.UTF8.GetBytes(supplied));
        var right = SHA256.HashData(Encoding.UTF8.GetBytes(expected));
        return CryptographicOperations.FixedTimeEquals(left, right);
    }

    private static AuditEvent ActionEvent(IntegrationConnection connection, string action, Guid documentId,
        bool succeeded, string? error) => new(Guid.NewGuid(), connection.TenantId,
        $"integration:power-automate:{connection.ConnectionId:N}",
        succeeded ? AuditAction.PowerAutomateActionInvoked : AuditAction.PowerAutomateActionRejected,
        "Document", documentId == Guid.Empty ? null : documentId.ToString(), succeeded, error,
        new Dictionary<string, string> { ["provider"] = PowerAutomateSettings.ProviderCode,
            ["connectionId"] = connection.ConnectionId.ToString(), ["action"] = action }, DateTimeOffset.UtcNow);

    internal sealed record PowerAutomateDocumentActionRequest(Guid DocumentId);
}
