using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Contentverse.Modules.Configuration;
using Contentverse.Modules.Identity;
using Contentverse.Modules.Licensing;
using Contentverse.Modules.Notifications;
using Contentverse.Modules.Repository;
using Contentverse.Modules.Tenancy;
using Microsoft.AspNetCore.Mvc;

namespace Contentverse.Api;

internal static class ExternalSignatureEndpoints
{
    public static void MapExternalSignatureEndpoints(this WebApplication app, IConfiguration configuration)
    {
        var documents = app.MapGroup("/api/documents").RequireAuthorizationIfKeycloak(configuration)
            .RequireRepositoryDocumentPermission(RepositoryPermissionCodes.Read);
        var shareDocuments = app.MapGroup("/api/documents").RequireAuthorizationIfKeycloak(configuration)
            .RequireRepositoryDocumentPermission(RepositoryPermissionCodes.Share);

        app.MapGet("/api/external-signatures/providers", async (ITenantContextAccessor tenant,
            IIdentityResolver identity, IIntegrationConnectionRepository connections, CancellationToken cancellationToken) =>
        {
            var user = await DocumentEndpoints.ResolveActiveUserAsync(tenant, identity, cancellationToken);
            if (user is null) return Results.Unauthorized();
            if (!user.CanManageDocuments())
                return Results.Json(new { error = "DocumentPermissionRequired" },
                    statusCode: StatusCodes.Status403Forbidden);
            var available = (await connections.ListAsync(tenant.Current.TenantId, cancellationToken))
                .Where(value => (value.ProviderCode == DocuSignSettings.ProviderCode ||
                                 value.ProviderCode == AdobeSignSettings.ProviderCode) &&
                                value.Status == IntegrationConnectionStatus.Active)
                .Select(value => new { value.ConnectionId, value.ProviderCode, value.DisplayName });
            return Results.Ok(available);
        }).RequireAuthorizationIfKeycloak(configuration);

        documents.MapGet("/{documentId:guid}/external-signatures", async (Guid documentId,
            ITenantContextAccessor tenant, IIdentityResolver identity, IDocumentRepository repository,
            IExternalSignatureRepository signatures, ISaasAdministrationRepository access,
            DeploymentProfile deployment, CancellationToken cancellationToken) =>
        {
            var user = await DocumentEndpoints.ResolveActiveUserAsync(tenant, identity, cancellationToken);
            if (user is null) return Results.Unauthorized();
            var document = await repository.FindByIdAsync(tenant.Current.TenantId, documentId, cancellationToken);
            if (document?.RoomId is not Guid roomId) return Results.NotFound();
            if (!await DocumentEndpoints.CanAccessRoomAsync(tenant, user, roomId, access, deployment, cancellationToken))
                return Results.Json(new { error = "RoomAccessDenied" }, statusCode: StatusCodes.Status403Forbidden);
            var values = await signatures.ListForDocumentAsync(
                tenant.Current.TenantId, documentId, cancellationToken);
            return Results.Ok(values.Select(ExternalSignatureEnvelopeSummary.From));
        });

        shareDocuments.MapPost("/{documentId:guid}/external-signatures/{providerCode}", async (Guid documentId,
            string providerCode, CreateExternalSignatureEnvelopeRequest request, ITenantContextAccessor tenant, IIdentityResolver identity,
            IDocumentRepository repository, IIntegrationConnectionRepository connections,
            IExternalSignatureRepository signatures, ISaasAdministrationRepository access,
            DeploymentProfile deployment, CancellationToken cancellationToken) =>
        {
            var user = await DocumentEndpoints.ResolveActiveUserAsync(tenant, identity, cancellationToken);
            if (user is null || !user.CanManageDocuments())
                return Results.Json(new { error = "DocumentPermissionRequired" }, statusCode: StatusCodes.Status403Forbidden);
            var document = await repository.FindByIdAsync(tenant.Current.TenantId, documentId, cancellationToken);
            if (document?.RoomId is not Guid roomId || document.CurrentVersionId is not Guid versionId)
                return Results.NotFound();
            if (!await DocumentEndpoints.CanAccessRoomAsync(tenant, user, roomId, access, deployment, cancellationToken))
                return Results.Json(new { error = "RoomAccessDenied" }, statusCode: StatusCodes.Status403Forbidden);
            var connection = await connections.FindAsync(tenant.Current.TenantId, request.ConnectionId, cancellationToken);
            if (connection is null || !connection.ProviderCode.Equals(providerCode, StringComparison.OrdinalIgnoreCase) ||
                (connection.ProviderCode != DocuSignSettings.ProviderCode && connection.ProviderCode != AdobeSignSettings.ProviderCode) ||
                connection.Status != IntegrationConnectionStatus.Active)
                return Results.BadRequest(new { error = "ActiveExternalSignatureConnectionRequired" });
            var connectionErrors = connection.ProviderCode == DocuSignSettings.ProviderCode
                ? DocuSignSettings.Validate(connection.Settings, out _)
                : AdobeSignSettings.Validate(connection.Settings, out _);
            if (connectionErrors.Count > 0 || string.IsNullOrWhiteSpace(connection.SecretReference))
                return Results.BadRequest(new { error = "ExternalSignatureConnectionInvalid", errors = connectionErrors });
            var manifest = await repository.GetManifestAsync(tenant.Current.TenantId, documentId, versionId, cancellationToken);
            var source = manifest?.Artifacts.FirstOrDefault(value => value.ArtifactType == DocumentArtifactType.Original &&
                value.MediaType.Equals("application/pdf", StringComparison.OrdinalIgnoreCase));
            if (source is null)
                return Results.BadRequest(new { error = "PdfSourceRequired", message = "The current document version must contain an original PDF artifact." });
            var validation = Validate(request);
            if (validation.Count > 0) return Results.BadRequest(new { error = "ExternalSignatureInvalid", errors = validation });
            var recipients = request.Recipients.Select((value, index) => new ExternalSignatureRecipient(
                value.Name.Trim(), value.Email.Trim(), value.RoutingOrder ?? index + 1,
                string.IsNullOrWhiteSpace(value.AnchorText) ? $"/sn{index + 1}/" : value.AnchorText.Trim())).ToArray();
            ExternalSignatureEnvelope envelope;
            try
            {
                envelope = await signatures.CreateAsync(new(
                    Guid.NewGuid(), tenant.Current.TenantId, request.ConnectionId, documentId, versionId,
                    source.ArtifactId, request.WorkflowInstanceId, request.WorkItemId, request.Subject.Trim(),
                    request.Message, recipients, 5, user.UserId), cancellationToken);
            }
            catch (InvalidOperationException)
            {
                return Results.BadRequest(new
                {
                    error = "ExternalSignatureUnavailable",
                    message = "The governed external-signature request could not be created."
                });
            }
            return Results.Accepted(
                $"/api/documents/{documentId}/external-signatures/{envelope.EnvelopeRequestId}",
                ExternalSignatureEnvelopeSummary.From(envelope));
        });

        app.MapPost("/api/integrations/docusign/connect/{connectionId:guid}", async (Guid connectionId,
            HttpRequest request, IIntegrationConnectionRepository connections, IExternalSignatureRepository signatures,
            ISecretValueResolver secrets, CancellationToken cancellationToken) =>
        {
            if (request.ContentLength is > 1_048_576) return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
            var connection = await connections.FindByIdAsync(connectionId, cancellationToken);
            if (connection is null || connection.ProviderCode != DocuSignSettings.ProviderCode ||
                connection.Status != IntegrationConnectionStatus.Active || string.IsNullOrWhiteSpace(connection.SecretReference))
                return Results.NotFound();
            var body = await BoundedRequestBodyReader.ReadAsync(request, 1_048_576, cancellationToken);
            if (body is null) return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
            if (body.Length == 0) return Results.BadRequest();
            var secret = await secrets.ResolveAsync(connection.TenantId, connection.SecretReference, cancellationToken);
            if (string.IsNullOrWhiteSpace(secret)) return Results.Unauthorized();
            DocuSignJwtCredential credential;
            try { credential = DocuSignJwtCredential.Parse(secret); }
            catch (ArgumentException) { return Results.Unauthorized(); }
            if (!request.Headers.TryGetValue("X-DocuSign-Signature-1", out var signature) ||
                !VerifySignature(body, signature.ToString(), credential.WebhookHmacSecret))
                return Results.Unauthorized();
            try
            {
                using var payload = JsonDocument.Parse(body);
                var root = payload.RootElement;
                var data = root.TryGetProperty("data", out var dataValue) ? dataValue : root;
                var summary = data.TryGetProperty("envelopeSummary", out var summaryValue) ? summaryValue : data;
                var envelopeId = Text(summary, "envelopeId") ?? Text(data, "envelopeId");
                var remoteStatus = Text(summary, "status") ?? Text(data, "status") ?? Text(root, "event");
                if (!string.IsNullOrWhiteSpace(envelopeId) && ParseStatus(remoteStatus) is { } status)
                    await signatures.MarkRemoteStatusAsync(connectionId, envelopeId, status,
                        remoteStatus, DateTimeOffset.UtcNow, null, null, null, cancellationToken);
            }
            catch (JsonException) { return Results.BadRequest(); }
            return Results.Accepted();
        }).WithMetadata(new RequestSizeLimitAttribute(1_048_576));

        app.MapGet("/api/integrations/adobe-sign/webhook/{connectionId:guid}", async (Guid connectionId,
            HttpRequest request, HttpResponse response, IIntegrationConnectionRepository connections,
            ISecretValueResolver secrets, CancellationToken cancellationToken) =>
        {
            var clientId = await ValidateAdobeClientIdAsync(connectionId, request, connections, secrets, cancellationToken);
            if (clientId is null) return Results.Unauthorized();
            response.Headers["X-AdobeSign-ClientId"] = clientId;
            return Results.Ok(new { xAdobeSignClientId = clientId });
        });

        app.MapPost("/api/integrations/adobe-sign/webhook/{connectionId:guid}", async (Guid connectionId,
            HttpRequest request, HttpResponse response, IIntegrationConnectionRepository connections,
            IExternalSignatureRepository signatures, ISecretValueResolver secrets, CancellationToken cancellationToken) =>
        {
            if (request.ContentLength is > 1_048_576) return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
            var clientId = await ValidateAdobeClientIdAsync(connectionId, request, connections, secrets, cancellationToken);
            if (clientId is null) return Results.Unauthorized();
            var body = await BoundedRequestBodyReader.ReadAsync(request, 1_048_576, cancellationToken);
            if (body is null) return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
            if (body.Length == 0) return Results.BadRequest();
            try
            {
                using var payload = JsonDocument.Parse(body);
                var root = payload.RootElement;
                var agreement = root.TryGetProperty("agreement", out var agreementValue) ? agreementValue : root;
                var agreementId = Text(agreement, "id") ?? Text(root, "agreementId");
                var remoteStatus = Text(agreement, "status") ?? Text(root, "event");
                if (!string.IsNullOrWhiteSpace(agreementId) && ParseAdobeStatus(remoteStatus) is { } status)
                    await signatures.MarkRemoteStatusAsync(connectionId, agreementId, status, remoteStatus,
                        DateTimeOffset.UtcNow, null, null, null, cancellationToken);
            }
            catch (JsonException) { return Results.BadRequest(); }
            response.Headers["X-AdobeSign-ClientId"] = clientId;
            return Results.Accepted(value: new { xAdobeSignClientId = clientId });
        }).WithMetadata(new RequestSizeLimitAttribute(1_048_576));
    }

    private static List<string> Validate(CreateExternalSignatureEnvelopeRequest value)
    {
        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(value.Subject) || value.Subject.Trim().Length > 200) errors.Add("Subject is required and cannot exceed 200 characters.");
        if (value.Message?.Length > 10000) errors.Add("Message cannot exceed 10,000 characters.");
        if (value.Recipients is null || value.Recipients.Count is < 1 or > 25) errors.Add("Provide between 1 and 25 recipients.");
        else foreach (var recipient in value.Recipients)
        {
            if (string.IsNullOrWhiteSpace(recipient.Name) || recipient.Name.Trim().Length > 160) errors.Add("Each recipient requires a valid name.");
            if (string.IsNullOrWhiteSpace(recipient.Email) || recipient.Email.Length > 320 || !recipient.Email.Contains('@')) errors.Add("Each recipient requires a valid email address.");
            if (recipient.RoutingOrder is < 1 or > 25) errors.Add("Recipient routing order must be between 1 and 25.");
            if (recipient.AnchorText?.Length > 100) errors.Add("Signature anchor cannot exceed 100 characters.");
        }
        return errors.Distinct().ToList();
    }

    private static bool VerifySignature(byte[] body, string received, string secret)
    {
        try
        {
            var expected = HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), body);
            return CryptographicOperations.FixedTimeEquals(expected, Convert.FromBase64String(received));
        }
        catch (FormatException) { return false; }
    }

    private static ExternalSignatureStatus? ParseStatus(string? value) => value?.ToLowerInvariant() switch
    {
        "sent" or "envelope-sent" => ExternalSignatureStatus.Sent,
        "delivered" or "envelope-delivered" => ExternalSignatureStatus.Delivered,
        "completed" or "envelope-completed" => ExternalSignatureStatus.Completed,
        "declined" or "envelope-declined" => ExternalSignatureStatus.Declined,
        "voided" or "envelope-voided" => ExternalSignatureStatus.Voided,
        _ => null
    };
    private static ExternalSignatureStatus? ParseAdobeStatus(string? value) => value?.ToUpperInvariant() switch
    {
        "OUT_FOR_SIGNATURE" or "AGREEMENT_ACTION_REQUESTED" => ExternalSignatureStatus.Sent,
        "SIGNED" or "APPROVED" or "AGREEMENT_WORKFLOW_COMPLETED" => ExternalSignatureStatus.Completed,
        "CANCELLED" or "EXPIRED" or "ABORTED" or "AGREEMENT_RECALLED" => ExternalSignatureStatus.Voided,
        "AGREEMENT_REJECTED" => ExternalSignatureStatus.Declined,
        _ => null
    };

    private static async ValueTask<string?> ValidateAdobeClientIdAsync(Guid connectionId, HttpRequest request,
        IIntegrationConnectionRepository connections, ISecretValueResolver secrets, CancellationToken cancellationToken)
    {
        var connection = await connections.FindByIdAsync(connectionId, cancellationToken);
        if (connection is null || connection.ProviderCode != AdobeSignSettings.ProviderCode ||
            connection.Status != IntegrationConnectionStatus.Active || string.IsNullOrWhiteSpace(connection.SecretReference))
            return null;
        var secret = await secrets.ResolveAsync(connection.TenantId, connection.SecretReference, cancellationToken);
        if (string.IsNullOrWhiteSpace(secret)) return null;
        AdobeSignOAuthCredential credential;
        try { credential = AdobeSignOAuthCredential.Parse(secret); }
        catch (ArgumentException) { return null; }
        var supplied = request.Headers["X-AdobeSign-ClientId"].ToString();
        var left = SHA256.HashData(Encoding.UTF8.GetBytes(supplied));
        var right = SHA256.HashData(Encoding.UTF8.GetBytes(credential.ClientId));
        return CryptographicOperations.FixedTimeEquals(left, right) ? credential.ClientId : null;
    }
    private static string? Text(JsonElement value, string name) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(name, out var property) && property.ValueKind == JsonValueKind.String
            ? property.GetString() : null;

    internal sealed record CreateExternalSignatureEnvelopeRequest(Guid ConnectionId, string Subject, string? Message,
        IReadOnlyList<ExternalSignatureRecipientRequest> Recipients, Guid? WorkflowInstanceId, Guid? WorkItemId);
    internal sealed record ExternalSignatureRecipientRequest(string Name, string Email, int? RoutingOrder, string? AnchorText);
    internal sealed record ExternalSignatureEnvelopeSummary(
        Guid EnvelopeRequestId, string ProviderCode, Guid DocumentId,
        Guid SourceVersionId, Guid SourceArtifactId, Guid? WorkflowInstanceId,
        Guid? WorkItemId, string Subject, ExternalSignatureStatus Status,
        Guid? SignedVersionId, int Attempt, int MaximumAttempts, string? ErrorCode,
        DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt, DateTimeOffset? CompletedAt)
    {
        public static ExternalSignatureEnvelopeSummary From(ExternalSignatureEnvelope value) => new(
            value.EnvelopeRequestId, value.ProviderCode, value.DocumentId,
            value.SourceVersionId, value.SourceArtifactId, value.WorkflowInstanceId,
            value.WorkItemId, value.Subject, value.Status, value.SignedVersionId,
            value.Attempt, value.MaximumAttempts, value.ErrorCode,
            value.CreatedAt, value.UpdatedAt, value.CompletedAt);
    }
}
