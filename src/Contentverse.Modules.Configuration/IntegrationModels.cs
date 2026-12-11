using System.Text.Json;

namespace Contentverse.Modules.Configuration;

public enum IntegrationAvailability { Available, InBuild, Planned }
public enum IntegrationConnectionStatus { Draft, Active, Disabled, NeedsAttention }
public enum IntegrationAuthenticationMode { None, OAuth2, ServiceAccount, ApiKey, WebhookSecret }
public enum IntegrationExecutionTrigger { Schedule, Manual, Webhook, Retry }
public enum IntegrationExecutionStatus { Processing, Succeeded, PartiallySucceeded, RetryScheduled, DeadLettered }
public enum IntegrationExecutionItemStatus { Processing, Succeeded, Skipped, Failed }
public enum ExternalSignatureStatus { Pending, Sending, Sent, Delivered, Completed, Declined, Voided, Failed, NeedsAttention }
public enum SalesforceDocumentLinkStatus { Pending, Publishing, Published, Failed, NeedsAttention }
public enum HubSpotDocumentLinkStatus { Pending, Publishing, Published, Failed, NeedsAttention }
public enum HubSpotWebhookEventStatus { Pending, Processing, Completed, Failed, NeedsAttention }
public enum SapDocumentLinkStatus { Pending, Publishing, Published, Failed, NeedsAttention }
public enum QuickBooksBillLinkStatus { Pending, Publishing, Published, Failed, NeedsAttention }
public enum QuickBooksPaymentStatus { Open, PartiallyPaid, Paid, Failed, Voided, Refunded, Unknown }
public enum BusinessCentralInvoiceLinkStatus { Pending, Publishing, Published, Failed, NeedsAttention }
public enum NetSuiteVendorBillLinkStatus { Pending, Publishing, Published, Failed, NeedsAttention }
public enum XeroBillLinkStatus { Pending, Publishing, Published, Failed, NeedsAttention }
public enum SageIntacctBillLinkStatus { Pending, Publishing, Published, Failed, NeedsAttention }

public sealed class IntegrationConnectionConcurrencyException(string message) : InvalidOperationException(message);

public sealed record IntegrationProviderDescriptor(
    string ProviderCode,
    string DisplayName,
    string Category,
    string Description,
    IntegrationAvailability Availability,
    IntegrationAuthenticationMode PreferredAuthenticationMode,
    string? ExistingRoute,
    IReadOnlyList<string> Capabilities);

public sealed record IntegrationConnection(
    Guid ConnectionId,
    string TenantId,
    string ProviderCode,
    string DisplayName,
    IntegrationConnectionStatus Status,
    IntegrationAuthenticationMode AuthenticationMode,
    string? EndpointUri,
    string? SecretReference,
    JsonElement Settings,
    DateTimeOffset? LastTestedAt,
    DateTimeOffset? LastSucceededAt,
    string? LastError,
    DateTimeOffset? NextRunAt,
    DateTimeOffset? LastRunAt,
    int FailureCount,
    string? ContinuationCursor,
    DateTimeOffset? LeaseExpiresAt,
    Guid? LastExecutionId,
    long Version,
    string CreatedBy,
    string UpdatedBy,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

public sealed record SaveIntegrationConnectionCommand(
    Guid ConnectionId,
    string TenantId,
    string ProviderCode,
    string DisplayName,
    IntegrationConnectionStatus Status,
    IntegrationAuthenticationMode AuthenticationMode,
    string? EndpointUri,
    string? SecretReference,
    JsonElement Settings,
    long? ExpectedVersion,
    string UserId);

public sealed record IntegrationExecution(
    Guid ExecutionId,
    string TenantId,
    string ProviderCode,
    string SourceType,
    Guid SourceId,
    IntegrationExecutionTrigger Trigger,
    IntegrationExecutionStatus Status,
    int Attempt,
    int MaximumAttempts,
    int DiscoveredCount,
    int SucceededCount,
    int SkippedCount,
    int FailedCount,
    string? ContinuationCursor,
    string? ErrorCode,
    string? ErrorMessage,
    string WorkerId,
    DateTimeOffset StartedAt,
    DateTimeOffset? CompletedAt,
    DateTimeOffset? NextRetryAt,
    DateTimeOffset CreatedAt);

public sealed record StartIntegrationExecutionCommand(
    Guid ExecutionId,
    string TenantId,
    string ProviderCode,
    string SourceType,
    Guid SourceId,
    IntegrationExecutionTrigger Trigger,
    int Attempt,
    int MaximumAttempts,
    string WorkerId,
    DateTimeOffset StartedAt);

public sealed record CompleteIntegrationExecutionCommand(
    Guid ExecutionId,
    string TenantId,
    IntegrationExecutionStatus Status,
    int DiscoveredCount,
    int SucceededCount,
    int SkippedCount,
    int FailedCount,
    string? ContinuationCursor,
    string? ErrorCode,
    string? ErrorMessage,
    DateTimeOffset? NextRetryAt,
    DateTimeOffset CompletedAt);

public sealed record IntegrationExecutionItem(
    Guid ItemId,
    Guid ExecutionId,
    string TenantId,
    string ProviderCode,
    Guid SourceId,
    string SourceKey,
    string SourceFingerprint,
    IntegrationExecutionItemStatus Status,
    Guid? CaptureSessionId,
    string? ErrorCode,
    string? ErrorMessage,
    DateTimeOffset StartedAt,
    DateTimeOffset? CompletedAt);

public sealed record RecordIntegrationExecutionItemCommand(
    Guid ItemId,
    Guid ExecutionId,
    string TenantId,
    string ProviderCode,
    Guid SourceId,
    string SourceKey,
    string SourceFingerprint,
    IntegrationExecutionItemStatus Status,
    Guid? CaptureSessionId,
    string? ErrorCode,
    string? ErrorMessage,
    DateTimeOffset StartedAt,
    DateTimeOffset? CompletedAt);

public sealed record IntegrationExecutionHealth(
    int Processing,
    int RetryScheduled,
    int DeadLettered,
    int SucceededLast24Hours,
    int FailedItemsLast24Hours,
    DateTimeOffset? LastSucceededAt,
    DateTimeOffset? LastFailedAt);

public sealed record ExternalSignatureRecipient(string Name, string Email, int RoutingOrder, string AnchorText);

public sealed record ExternalSignatureEnvelope(
    Guid EnvelopeRequestId, string TenantId, Guid ConnectionId, string ProviderCode,
    Guid DocumentId, Guid SourceVersionId, Guid SourceArtifactId,
    Guid? WorkflowInstanceId, Guid? WorkItemId, string Subject, string? Message,
    IReadOnlyList<ExternalSignatureRecipient> Recipients, ExternalSignatureStatus Status,
    string? ExternalEnvelopeId, Guid? SignedVersionId, int Attempt, int MaximumAttempts,
    string? ErrorCode, string? ErrorMessage, string CreatedBy,
    DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt, DateTimeOffset? CompletedAt,
    Guid? LeaseId, DateTimeOffset? LeaseExpiresAt);

public sealed record CreateExternalSignatureEnvelopeCommand(
    Guid EnvelopeRequestId, string TenantId, Guid ConnectionId, Guid DocumentId,
    Guid SourceVersionId, Guid SourceArtifactId, Guid? WorkflowInstanceId, Guid? WorkItemId,
    string Subject, string? Message, IReadOnlyList<ExternalSignatureRecipient> Recipients,
    int MaximumAttempts, string CreatedBy);

public sealed record SalesforceDocumentLink(
    Guid LinkRequestId, string TenantId, Guid ConnectionId, Guid DocumentId, Guid SourceVersionId,
    Guid SourceArtifactId, string RecordType, string RecordId, string? RecordName,
    Guid? WorkflowInstanceId, string StatusSnapshot, SalesforceDocumentLinkStatus Status,
    string? ContentVersionId, string? ContentDocumentId, int Attempt, int MaximumAttempts,
    string? ErrorCode, string? ErrorMessage, string CreatedBy,
    DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt, DateTimeOffset? CompletedAt);

public sealed record CreateSalesforceDocumentLinkCommand(
    Guid LinkRequestId, string TenantId, Guid ConnectionId, Guid DocumentId, Guid SourceVersionId,
    Guid SourceArtifactId, string RecordType, string RecordId, string? RecordName,
    Guid? WorkflowInstanceId, string StatusSnapshot, int MaximumAttempts, string CreatedBy);

public sealed record HubSpotDocumentLink(
    Guid LinkRequestId, string TenantId, Guid ConnectionId, Guid DocumentId, Guid SourceVersionId,
    string RecordType, string RecordId, string? RecordName, Guid? WorkflowInstanceId,
    string StatusSnapshot, HubSpotDocumentLinkStatus Status, string? NoteId, string? DocumentUri,
    int Attempt, int MaximumAttempts, string? ErrorCode, string? ErrorMessage, string CreatedBy,
    DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt, DateTimeOffset? CompletedAt);

public sealed record CreateHubSpotDocumentLinkCommand(
    Guid LinkRequestId, string TenantId, Guid ConnectionId, Guid DocumentId, Guid SourceVersionId,
    string RecordType, string RecordId, string? RecordName, Guid? WorkflowInstanceId,
    string StatusSnapshot, int MaximumAttempts, string CreatedBy);

public sealed record HubSpotWebhookEvent(
    Guid WebhookEventId, string TenantId, Guid ConnectionId, string ExternalEventId,
    string SubscriptionType, string RecordType, string RecordId, string? PropertyName,
    string? PropertyValue, DateTimeOffset OccurredAt, HubSpotWebhookEventStatus Status,
    int Attempt, int MaximumAttempts, string? ErrorCode, string? ErrorMessage,
    DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt, DateTimeOffset? CompletedAt);

public sealed record CreateHubSpotWebhookEventCommand(
    Guid WebhookEventId, string TenantId, Guid ConnectionId, string ExternalEventId,
    string SubscriptionType, string RecordType, string RecordId, string? PropertyName,
    string? PropertyValue, DateTimeOffset OccurredAt, string PayloadJson, int MaximumAttempts);

public sealed record QuickBooksBillLink(
    Guid LinkRequestId, string TenantId, Guid ConnectionId, Guid DocumentId, Guid SourceVersionId,
    Guid WorkflowInstanceId, string ApprovalOutcome, string VendorId, string? VendorName,
    string ExpenseAccountId, string? ExpenseAccountName, string? InvoiceNumber, decimal Amount,
    DateOnly TransactionDate, DateOnly? DueDate, string? Memo, QuickBooksBillLinkStatus Status,
    string? ExternalBillId, string? SyncToken, QuickBooksPaymentStatus PaymentStatus,
    decimal? Balance, decimal? TotalAmount, string? DocumentUri, DateTimeOffset? LastStatusSyncAt,
    int Attempt, int MaximumAttempts, string? ErrorCode, string? ErrorMessage, string CreatedBy,
    DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt, DateTimeOffset? CompletedAt);

public sealed record CreateQuickBooksBillLinkCommand(
    Guid LinkRequestId, string TenantId, Guid ConnectionId, Guid DocumentId, Guid SourceVersionId,
    Guid WorkflowInstanceId, string ApprovalOutcome, string VendorId, string? VendorName,
    string ExpenseAccountId, string? ExpenseAccountName, string? InvoiceNumber, decimal Amount,
    DateOnly TransactionDate, DateOnly? DueDate, string? Memo, int MaximumAttempts, string CreatedBy);

public sealed record BusinessCentralInvoiceLink(
    Guid LinkRequestId, string TenantId, Guid ConnectionId, Guid DocumentId, Guid SourceVersionId,
    Guid WorkflowInstanceId, string ApprovalOutcome, Guid VendorId, string? VendorName,
    Guid AccountId, string? AccountName, string? InvoiceNumber, decimal Amount,
    DateOnly InvoiceDate, DateOnly? DueDate, string? Memo, BusinessCentralInvoiceLinkStatus Status,
    Guid? ExternalInvoiceId, string? ExternalInvoiceNumber, QuickBooksPaymentStatus PaymentStatus,
    string? RemoteStatus, string? DocumentUri, DateTimeOffset? LastStatusSyncAt,
    int Attempt, int MaximumAttempts, string? ErrorCode, string? ErrorMessage, string CreatedBy,
    DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt, DateTimeOffset? CompletedAt);

public sealed record CreateBusinessCentralInvoiceLinkCommand(
    Guid LinkRequestId, string TenantId, Guid ConnectionId, Guid DocumentId, Guid SourceVersionId,
    Guid WorkflowInstanceId, string ApprovalOutcome, Guid VendorId, string? VendorName,
    Guid AccountId, string? AccountName, string? InvoiceNumber, decimal Amount,
    DateOnly InvoiceDate, DateOnly? DueDate, string? Memo, int MaximumAttempts, string CreatedBy);

public sealed record NetSuiteVendorBillLink(
    Guid LinkRequestId, string TenantId, Guid ConnectionId, Guid DocumentId, Guid SourceVersionId,
    Guid WorkflowInstanceId, string ApprovalOutcome, long VendorId, string? VendorName,
    long ExpenseAccountId, string? ExpenseAccountName, string? InvoiceNumber, decimal Amount,
    DateOnly InvoiceDate, DateOnly? DueDate, string? Memo, NetSuiteVendorBillLinkStatus Status,
    long? ExternalBillId, string? ExternalBillNumber, QuickBooksPaymentStatus PaymentStatus,
    string? RemoteStatus, decimal? Balance, decimal? TotalAmount, string? DocumentUri,
    DateTimeOffset? LastStatusSyncAt, int Attempt, int MaximumAttempts, string? ErrorCode,
    string? ErrorMessage, string CreatedBy, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt,
    DateTimeOffset? CompletedAt);

public sealed record CreateNetSuiteVendorBillLinkCommand(
    Guid LinkRequestId, string TenantId, Guid ConnectionId, Guid DocumentId, Guid SourceVersionId,
    Guid WorkflowInstanceId, string ApprovalOutcome, long VendorId, string? VendorName,
    long ExpenseAccountId, string? ExpenseAccountName, string? InvoiceNumber, decimal Amount,
    DateOnly InvoiceDate, DateOnly? DueDate, string? Memo, int MaximumAttempts, string CreatedBy);

public sealed record XeroBillLink(
    Guid LinkRequestId, string TenantId, Guid ConnectionId, Guid DocumentId, Guid SourceVersionId,
    Guid WorkflowInstanceId, string ApprovalOutcome, Guid ContactId, string? ContactName,
    Guid AccountId, string? AccountCode, string? AccountName, string? InvoiceNumber, decimal Amount,
    DateOnly InvoiceDate, DateOnly? DueDate, string? Memo, XeroBillLinkStatus Status,
    Guid? ExternalInvoiceId, string? ExternalInvoiceNumber, string? RemoteStatus,
    QuickBooksPaymentStatus PaymentStatus, decimal? AmountDue, decimal? TotalAmount,
    string? DocumentUri, DateTimeOffset? LastStatusSyncAt, int Attempt, int MaximumAttempts,
    string? ErrorCode, string? ErrorMessage, string CreatedBy, DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt, DateTimeOffset? CompletedAt);

public sealed record CreateXeroBillLinkCommand(
    Guid LinkRequestId, string TenantId, Guid ConnectionId, Guid DocumentId, Guid SourceVersionId,
    Guid WorkflowInstanceId, string ApprovalOutcome, Guid ContactId, string? ContactName,
    Guid AccountId, string? AccountCode, string? AccountName, string? InvoiceNumber, decimal Amount,
    DateOnly InvoiceDate, DateOnly? DueDate, string? Memo, int MaximumAttempts, string CreatedBy);

public sealed record SageIntacctBillLink(
    Guid LinkRequestId,string TenantId,Guid ConnectionId,Guid DocumentId,Guid SourceVersionId,Guid WorkflowInstanceId,string ApprovalOutcome,
    string VendorId,string? VendorName,string GlAccountNo,string? GlAccountName,string? InvoiceNumber,decimal Amount,DateOnly InvoiceDate,DateOnly? DueDate,string? Memo,
    SageIntacctBillLinkStatus Status,long? ExternalBillId,string? ExternalBillNumber,string? RemoteStatus,QuickBooksPaymentStatus PaymentStatus,
    decimal? AmountDue,decimal? TotalAmount,string? DocumentUri,DateTimeOffset? LastStatusSyncAt,int Attempt,int MaximumAttempts,string? ErrorCode,string? ErrorMessage,
    string CreatedBy,DateTimeOffset CreatedAt,DateTimeOffset UpdatedAt,DateTimeOffset? CompletedAt);
public sealed record CreateSageIntacctBillLinkCommand(
    Guid LinkRequestId,string TenantId,Guid ConnectionId,Guid DocumentId,Guid SourceVersionId,Guid WorkflowInstanceId,string ApprovalOutcome,
    string VendorId,string? VendorName,string GlAccountNo,string? GlAccountName,string? InvoiceNumber,decimal Amount,DateOnly InvoiceDate,DateOnly? DueDate,string? Memo,int MaximumAttempts,string CreatedBy);

public sealed record SapDocumentLink(
    Guid LinkRequestId, string TenantId, Guid ConnectionId, Guid DocumentId, Guid SourceVersionId,
    Guid SourceArtifactId, string LogicalObjectType, string SapObjectType, string ObjectKey,
    string? ObjectLabel, Guid? WorkflowInstanceId, string StatusSnapshot, SapDocumentLinkStatus Status,
    string? AttachmentId, string? ExternalUri, int Attempt, int MaximumAttempts,
    string? ErrorCode, string? ErrorMessage, string CreatedBy,
    DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt, DateTimeOffset? CompletedAt);

public sealed record CreateSapDocumentLinkCommand(
    Guid LinkRequestId, string TenantId, Guid ConnectionId, Guid DocumentId, Guid SourceVersionId,
    Guid SourceArtifactId, string LogicalObjectType, string SapObjectType, string ObjectKey,
    string? ObjectLabel, Guid? WorkflowInstanceId, string StatusSnapshot, int MaximumAttempts, string CreatedBy);

public static class IntegrationRetryPolicy
{
    public const int DefaultMaximumAttempts = 5;

    public static TimeSpan DelayForAttempt(int attempt) => TimeSpan.FromMinutes(
        Math.Min(60, Math.Pow(2, Math.Clamp(attempt - 1, 0, 6))));
}

public sealed record EmailIngestionSettings(
    string MailProvider,
    string Mailbox,
    string FolderId,
    Guid CaptureProfileId,
    int IntervalMinutes,
    bool CaptureOriginalMessage,
    bool CaptureAttachments,
    bool IncludeInlineAttachments,
    int MaximumMessagesPerRun)
{
    public const string ProviderCode = "email-ingestion";
    public const string Microsoft365Provider = "Microsoft365";

    public static IReadOnlyList<string> Validate(JsonElement settings, out EmailIngestionSettings? value)
    {
        value = null;
        var errors = new List<string>();
        if (settings.ValueKind != JsonValueKind.Object)
        {
            errors.Add("Email ingestion settings must be a JSON object.");
            return errors;
        }
        var mailProvider = Text(settings, "mailProvider") ?? Microsoft365Provider;
        var mailbox = Text(settings, "mailbox");
        var folderId = Text(settings, "folderId") ?? "inbox";
        var captureProfileText = Text(settings, "captureProfileId");
        var interval = Integer(settings, "intervalMinutes", 15);
        var maximum = Integer(settings, "maximumMessagesPerRun", 25);
        var captureOriginal = Boolean(settings, "captureOriginalMessage", false);
        var captureAttachments = Boolean(settings, "captureAttachments", true);
        var includeInline = Boolean(settings, "includeInlineAttachments", false);
        if (!mailProvider.Equals(Microsoft365Provider, StringComparison.OrdinalIgnoreCase))
            errors.Add("Microsoft 365 email ingestion requires the Microsoft365 mail provider.");
        if (string.IsNullOrWhiteSpace(mailbox) || mailbox.Length > 320 || !mailbox.Contains('@'))
            errors.Add("A valid Microsoft 365 mailbox address is required.");
        if (string.IsNullOrWhiteSpace(folderId) || folderId.Length > 512 || folderId.Any(char.IsControl))
            errors.Add("Mailbox folder is invalid.");
        if (!Guid.TryParse(captureProfileText, out var captureProfileId) || captureProfileId == Guid.Empty)
            errors.Add("Select a Capture Profile for email attachments.");
        if (interval is < 5 or > 10080)
            errors.Add("Polling interval must be between 5 and 10,080 minutes.");
        if (maximum is < 1 or > 100)
            errors.Add("Messages per run must be between 1 and 100.");
        if (!captureOriginal && !captureAttachments)
            errors.Add("Select original email, attachments, or both for capture.");
        if (errors.Count == 0)
            value = new(Microsoft365Provider, mailbox!.Trim(), folderId!.Trim(), captureProfileId, interval,
                captureOriginal, captureAttachments, includeInline, maximum);
        return errors;
    }

    private static string? Text(JsonElement root, string name) =>
        root.TryGetProperty(name, out var property) && property.ValueKind == JsonValueKind.String
            ? property.GetString() : null;
    private static int Integer(JsonElement root, string name, int fallback) =>
        root.TryGetProperty(name, out var property) && property.TryGetInt32(out var value) ? value : fallback;
    private static bool Boolean(JsonElement root, string name, bool fallback) =>
        root.TryGetProperty(name, out var property) && property.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? property.GetBoolean() : fallback;
}

public sealed record GmailIngestionSettings(
    string Mailbox,
    string LabelId,
    Guid CaptureProfileId,
    int IntervalMinutes,
    bool CaptureOriginalMessage,
    bool CaptureAttachments,
    bool IncludeInlineAttachments,
    int MaximumMessagesPerRun)
{
    public const string ProviderCode = "gmail-ingestion";

    public static IReadOnlyList<string> Validate(JsonElement settings, out GmailIngestionSettings? value)
    {
        value = null;
        var errors = new List<string>();
        if (settings.ValueKind != JsonValueKind.Object)
        {
            errors.Add("Gmail ingestion settings must be a JSON object.");
            return errors;
        }
        var mailbox = Text(settings, "mailbox");
        var labelId = Text(settings, "labelId") ?? "INBOX";
        var captureProfileText = Text(settings, "captureProfileId");
        var interval = Integer(settings, "intervalMinutes", 15);
        var maximum = Integer(settings, "maximumMessagesPerRun", 25);
        var captureOriginal = Boolean(settings, "captureOriginalMessage", true);
        var captureAttachments = Boolean(settings, "captureAttachments", true);
        var includeInline = Boolean(settings, "includeInlineAttachments", false);
        if (string.IsNullOrWhiteSpace(mailbox) || mailbox.Length > 320 || !mailbox.Contains('@'))
            errors.Add("A valid Gmail or Google Workspace mailbox address is required.");
        if (string.IsNullOrWhiteSpace(labelId) || labelId.Length > 512 || labelId.Any(char.IsControl))
            errors.Add("Gmail label is invalid.");
        if (!Guid.TryParse(captureProfileText, out var captureProfileId) || captureProfileId == Guid.Empty)
            errors.Add("Select a Capture Profile for Gmail content.");
        if (interval is < 5 or > 10080)
            errors.Add("Polling interval must be between 5 and 10,080 minutes.");
        if (maximum is < 1 or > 100)
            errors.Add("Messages per run must be between 1 and 100.");
        if (!captureOriginal && !captureAttachments)
            errors.Add("Select original email, attachments, or both for capture.");
        if (errors.Count == 0)
            value = new(mailbox!.Trim(), labelId!.Trim(), captureProfileId, interval,
                captureOriginal, captureAttachments, includeInline, maximum);
        return errors;
    }

    private static string? Text(JsonElement root, string name) =>
        root.TryGetProperty(name, out var property) && property.ValueKind == JsonValueKind.String
            ? property.GetString() : null;
    private static int Integer(JsonElement root, string name, int fallback) =>
        root.TryGetProperty(name, out var property) && property.TryGetInt32(out var value) ? value : fallback;
    private static bool Boolean(JsonElement root, string name, bool fallback) =>
        root.TryGetProperty(name, out var property) && property.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? property.GetBoolean() : fallback;
}

public sealed record GmailOAuthCredential(string ClientId, string ClientSecret, string RefreshToken)
{
    public static GmailOAuthCredential Parse(string value)
    {
        try
        {
            using var document = JsonDocument.Parse(value);
            var root = document.RootElement;
            var clientId = root.GetProperty("clientId").GetString()?.Trim();
            var clientSecret = root.GetProperty("clientSecret").GetString();
            var refreshToken = root.GetProperty("refreshToken").GetString();
            if (string.IsNullOrWhiteSpace(clientId) || clientId.Length > 512 ||
                string.IsNullOrWhiteSpace(clientSecret) || clientSecret.Length > 4096 ||
                string.IsNullOrWhiteSpace(refreshToken) || refreshToken.Length > 8192)
                throw new FormatException();
            return new(clientId, clientSecret, refreshToken);
        }
        catch (Exception exception) when (exception is JsonException or KeyNotFoundException or FormatException)
        {
            throw new ArgumentException(
                "Gmail credential must contain clientId, clientSecret, and refreshToken.", nameof(value));
        }
    }
}

public sealed record GoogleDriveOAuthCredential(string ClientId, string ClientSecret, string RefreshToken)
{
    public static GoogleDriveOAuthCredential Parse(string value)
    {
        try
        {
            using var document = JsonDocument.Parse(value);
            var root = document.RootElement;
            var clientId = root.GetProperty("clientId").GetString()?.Trim();
            var clientSecret = root.GetProperty("clientSecret").GetString();
            var refreshToken = root.GetProperty("refreshToken").GetString();
            if (string.IsNullOrWhiteSpace(clientId) || clientId.Length > 512 ||
                string.IsNullOrWhiteSpace(clientSecret) || clientSecret.Length > 4096 ||
                string.IsNullOrWhiteSpace(refreshToken) || refreshToken.Length > 8192)
                throw new FormatException();
            return new(clientId, clientSecret, refreshToken);
        }
        catch (Exception exception) when (exception is JsonException or KeyNotFoundException or FormatException)
        {
            throw new ArgumentException(
                "Google Drive credential must contain clientId, clientSecret, and refreshToken.", nameof(value));
        }
    }
}

public sealed record MicrosoftGraphOAuthCredential(string TenantId, string ClientId, string ClientSecret)
{
    public static MicrosoftGraphOAuthCredential Parse(string value)
    {
        try
        {
            using var document = JsonDocument.Parse(value);
            var root = document.RootElement;
            var tenantId = root.GetProperty("tenantId").GetString()?.Trim();
            var clientId = root.GetProperty("clientId").GetString()?.Trim();
            var clientSecret = root.GetProperty("clientSecret").GetString();
            if (string.IsNullOrWhiteSpace(tenantId) || tenantId.Length > 255 ||
                tenantId.Any(character => !(char.IsLetterOrDigit(character) || character is '-' or '.')) ||
                !Guid.TryParse(clientId, out _) || string.IsNullOrWhiteSpace(clientSecret) || clientSecret.Length > 4096)
                throw new FormatException();
            return new(tenantId, clientId!, clientSecret);
        }
        catch (Exception exception) when (exception is JsonException or KeyNotFoundException or FormatException)
        {
            throw new ArgumentException(
                "Microsoft Graph credential must contain tenantId, clientId, and clientSecret.", nameof(value));
        }
    }
}

public sealed record Microsoft365DriveSettings(
    string DriveId,
    string FolderItemId,
    Guid CaptureProfileId,
    int IntervalMinutes,
    int MaximumItemsPerRun)
{
    public const string ProviderCode = "microsoft-365";

    public static IReadOnlyList<string> Validate(JsonElement settings, out Microsoft365DriveSettings? value)
    {
        value = null;
        var errors = new List<string>();
        if (settings.ValueKind != JsonValueKind.Object)
        {
            errors.Add("Microsoft 365 settings must be a JSON object.");
            return errors;
        }
        var driveId = Text(settings, "driveId");
        var folderId = Text(settings, "folderItemId") ?? "root";
        var profileText = Text(settings, "captureProfileId");
        var interval = Integer(settings, "intervalMinutes", 15);
        var maximum = Integer(settings, "maximumItemsPerRun", 50);
        if (!SafeIdentifier(driveId, 512)) errors.Add("A valid SharePoint or OneDrive drive ID is required.");
        if (!SafeIdentifier(folderId, 512)) errors.Add("Drive folder item ID is invalid.");
        if (!Guid.TryParse(profileText, out var profileId) || profileId == Guid.Empty)
            errors.Add("Select a Capture Profile for Microsoft 365 files.");
        if (interval is < 5 or > 10080) errors.Add("Polling interval must be between 5 and 10,080 minutes.");
        if (maximum is < 1 or > 200) errors.Add("Items per run must be between 1 and 200.");
        if (errors.Count == 0) value = new(driveId!.Trim(), folderId!.Trim(), profileId, interval, maximum);
        return errors;
    }

    private static bool SafeIdentifier(string? value, int maximum) => !string.IsNullOrWhiteSpace(value) &&
        value.Length <= maximum && !value.Any(char.IsControl) && !value.Contains('/') && !value.Contains('\\');
    private static string? Text(JsonElement root, string name) =>
        root.TryGetProperty(name, out var property) && property.ValueKind == JsonValueKind.String
            ? property.GetString() : null;
    private static int Integer(JsonElement root, string name, int fallback) =>
        root.TryGetProperty(name, out var property) && property.TryGetInt32(out var value) ? value : fallback;
}

public sealed record MicrosoftTeamsSettings(
    string TeamId,
    string ChannelId,
    string ContentverseBaseUri,
    IReadOnlyList<string> EventTypes,
    int DeliveryIntervalMinutes,
    int MaximumEventsPerRun)
{
    public const string ProviderCode = "microsoft-teams";
    public static readonly IReadOnlySet<string> SupportedEventTypes = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "workflow.instance_started", "workflow.task_completed", "workflow.task_reassigned",
        "workflow.task_signed", "workflow.instance_terminated", "workflow.instance_cancelled"
    };

    public static IReadOnlyList<string> Validate(JsonElement settings, out MicrosoftTeamsSettings? value)
    {
        value = null;
        var errors = new List<string>();
        if (settings.ValueKind != JsonValueKind.Object)
        {
            errors.Add("Microsoft Teams settings must be a JSON object.");
            return errors;
        }
        var teamId = Text(settings, "teamId")?.Trim();
        var channelId = Text(settings, "channelId")?.Trim();
        var baseUri = Text(settings, "contentverseBaseUri")?.TrimEnd('/');
        var events = Strings(settings, "eventTypes");
        var interval = Integer(settings, "deliveryIntervalMinutes", 1);
        var maximum = Integer(settings, "maximumEventsPerRun", 25);
        if (!Guid.TryParse(teamId, out var team) || team == Guid.Empty)
            errors.Add("A valid Microsoft Team ID is required.");
        if (!SafeIdentifier(channelId, 512)) errors.Add("A valid Microsoft Teams channel ID is required.");
        if (!SafeContentverseUri(baseUri)) errors.Add("A public HTTPS Contentverse base URL is required.");
        if (events.Any(item => !SupportedEventTypes.Contains(item)))
            errors.Add("Microsoft Teams contains an unsupported workflow event type.");
        if (interval is < 1 or > 1440) errors.Add("Teams delivery interval must be between 1 and 1,440 minutes.");
        if (maximum is < 1 or > 100) errors.Add("Teams events per run must be between 1 and 100.");
        if (errors.Count == 0) value = new(teamId!, channelId!, baseUri!, events, interval, maximum);
        return errors;
    }

    private static bool SafeIdentifier(string? text, int maximum) => text is { Length: > 0 } &&
        text.Length <= maximum && !text.Any(char.IsControl) && !text.Contains('/') && !text.Contains('\\');
    private static bool SafeContentverseUri(string? text) => Uri.TryCreate(text, UriKind.Absolute, out var uri) &&
        uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort && string.IsNullOrEmpty(uri.UserInfo) &&
        string.IsNullOrEmpty(uri.Query) && string.IsNullOrEmpty(uri.Fragment) &&
        !uri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase) && !System.Net.IPAddress.TryParse(uri.Host, out _);
    private static string? Text(JsonElement root, string name) => root.TryGetProperty(name, out var property) &&
        property.ValueKind == JsonValueKind.String ? property.GetString() : null;
    private static int Integer(JsonElement root, string name, int fallback) => root.TryGetProperty(name, out var property) &&
        property.TryGetInt32(out var result) ? result : fallback;
    private static IReadOnlyList<string> Strings(JsonElement root, string name) => root.TryGetProperty(name, out var property) &&
        property.ValueKind == JsonValueKind.Array
        ? property.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.String)
            .Select(item => item.GetString()?.Trim()).Where(item => !string.IsNullOrWhiteSpace(item))
            .Select(item => item!).Distinct(StringComparer.OrdinalIgnoreCase).Take(20).ToArray()
        : [];
}

public sealed record MicrosoftTeamsCredential(
    string TenantId, string ClientId, string ClientSecret, string WorkflowWebhookUrl)
{
    public static MicrosoftTeamsCredential Parse(string value)
    {
        try
        {
            using var document = JsonDocument.Parse(value);
            var root = document.RootElement;
            var graph = MicrosoftGraphOAuthCredential.Parse(value);
            var webhook = root.GetProperty("workflowWebhookUrl").GetString()?.Trim();
            if (!Uri.TryCreate(webhook, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps ||
                !uri.IsDefaultPort || !string.IsNullOrEmpty(uri.UserInfo) || !string.IsNullOrEmpty(uri.Fragment) ||
                webhook!.Length > 8192) throw new FormatException();
            return new(graph.TenantId, graph.ClientId, graph.ClientSecret, webhook);
        }
        catch (Exception exception) when (exception is JsonException or KeyNotFoundException or FormatException or ArgumentException)
        {
            throw new ArgumentException(
                "Microsoft Teams credential must contain tenantId, clientId, clientSecret, and workflowWebhookUrl.", nameof(value));
        }
    }
}

public sealed record DocuSignSettings(string AccountId, string ApiBaseUri, string OAuthBaseUri, int StatusPollMinutes)
{
    public const string ProviderCode = "docusign";

    public static IReadOnlyList<string> Validate(JsonElement settings, out DocuSignSettings? value)
    {
        value = null;
        var errors = new List<string>();
        if (settings.ValueKind != JsonValueKind.Object)
        {
            errors.Add("DocuSign settings must be a JSON object.");
            return errors;
        }
        var accountId = Text(settings, "accountId");
        var apiBaseUri = Text(settings, "apiBaseUri")?.TrimEnd('/');
        var oauthBaseUri = Text(settings, "oauthBaseUri")?.TrimEnd('/') ?? "https://account-d.docusign.com";
        var poll = Integer(settings, "statusPollMinutes", 5);
        if (string.IsNullOrWhiteSpace(accountId) || accountId.Length > 100 || accountId.Any(char.IsControl))
            errors.Add("A valid DocuSign account ID is required.");
        if (!SafeUri(apiBaseUri)) errors.Add("DocuSign API base URL must be an approved HTTPS DocuSign host.");
        if (!SafeUri(oauthBaseUri)) errors.Add("DocuSign OAuth base URL must be an approved HTTPS DocuSign host.");
        if (poll is < 1 or > 1440) errors.Add("Status polling interval must be between 1 and 1,440 minutes.");
        if (errors.Count == 0) value = new(accountId!.Trim(), apiBaseUri!, oauthBaseUri!, poll);
        return errors;
    }

    private static bool SafeUri(string? text) => Uri.TryCreate(text, UriKind.Absolute, out var uri) &&
        uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort &&
        (uri.Host.Equals("docusign.net", StringComparison.OrdinalIgnoreCase) ||
         uri.Host.EndsWith(".docusign.net", StringComparison.OrdinalIgnoreCase) ||
         uri.Host.Equals("docusign.com", StringComparison.OrdinalIgnoreCase) ||
         uri.Host.EndsWith(".docusign.com", StringComparison.OrdinalIgnoreCase));
    private static string? Text(JsonElement root, string name) =>
        root.TryGetProperty(name, out var property) && property.ValueKind == JsonValueKind.String ? property.GetString() : null;
    private static int Integer(JsonElement root, string name, int fallback) =>
        root.TryGetProperty(name, out var property) && property.TryGetInt32(out var result) ? result : fallback;
}

public sealed record DocuSignJwtCredential(string IntegrationKey, string UserId, string RsaPrivateKey, string WebhookHmacSecret)
{
    public static DocuSignJwtCredential Parse(string value)
    {
        try
        {
            using var document = JsonDocument.Parse(value);
            var root = document.RootElement;
            var integrationKey = root.GetProperty("integrationKey").GetString()?.Trim();
            var userId = root.GetProperty("userId").GetString()?.Trim();
            var privateKey = root.GetProperty("rsaPrivateKey").GetString();
            var hmac = root.GetProperty("webhookHmacSecret").GetString();
            if (!Guid.TryParse(integrationKey, out _) || !Guid.TryParse(userId, out _) ||
                string.IsNullOrWhiteSpace(privateKey) || privateKey.Length > 32768 ||
                string.IsNullOrWhiteSpace(hmac) || hmac.Length > 4096) throw new FormatException();
            return new(integrationKey!, userId!, privateKey, hmac);
        }
        catch (Exception exception) when (exception is JsonException or KeyNotFoundException or FormatException)
        {
            throw new ArgumentException("DocuSign credential must contain integrationKey, userId, rsaPrivateKey, and webhookHmacSecret.", nameof(value));
        }
    }
}

public sealed record AdobeSignSettings(string ApiBaseUri, int StatusPollMinutes)
{
    public const string ProviderCode = "adobe-sign";

    public static IReadOnlyList<string> Validate(JsonElement settings, out AdobeSignSettings? value)
    {
        value = null;
        var errors = new List<string>();
        if (settings.ValueKind != JsonValueKind.Object)
        {
            errors.Add("Adobe Acrobat Sign settings must be a JSON object.");
            return errors;
        }
        var apiBaseUri = settings.TryGetProperty("apiBaseUri", out var apiValue) && apiValue.ValueKind == JsonValueKind.String
            ? apiValue.GetString()?.TrimEnd('/') : "https://api.na1.adobesign.com";
        var poll = settings.TryGetProperty("statusPollMinutes", out var pollValue) && pollValue.TryGetInt32(out var result)
            ? result : 5;
        if (!IsTrustedUri(apiBaseUri))
            errors.Add("Adobe Acrobat Sign API base URL must be an approved HTTPS Adobe Sign host.");
        if (poll is < 1 or > 1440) errors.Add("Adobe Acrobat Sign status polling must be between 1 and 1,440 minutes.");
        if (errors.Count == 0) value = new(apiBaseUri!, poll);
        return errors;
    }

    public static bool IsTrustedUri(string? text)
    {
        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps ||
            !uri.IsDefaultPort || !string.IsNullOrEmpty(uri.UserInfo) || !string.IsNullOrEmpty(uri.Fragment)) return false;
        return uri.Host.Equals("adobesign.com", StringComparison.OrdinalIgnoreCase) ||
               uri.Host.EndsWith(".adobesign.com", StringComparison.OrdinalIgnoreCase) ||
               uri.Host.Equals("echosign.com", StringComparison.OrdinalIgnoreCase) ||
               uri.Host.EndsWith(".echosign.com", StringComparison.OrdinalIgnoreCase);
    }
}

public sealed record AdobeSignOAuthCredential(string ClientId, string ClientSecret, string RefreshToken)
{
    public static AdobeSignOAuthCredential Parse(string value)
    {
        try
        {
            using var document = JsonDocument.Parse(value);
            var root = document.RootElement;
            var clientId = root.GetProperty("clientId").GetString()?.Trim();
            var clientSecret = root.GetProperty("clientSecret").GetString();
            var refreshToken = root.GetProperty("refreshToken").GetString();
            if (string.IsNullOrWhiteSpace(clientId) || clientId.Length > 512 ||
                string.IsNullOrWhiteSpace(clientSecret) || clientSecret.Length > 4096 ||
                string.IsNullOrWhiteSpace(refreshToken) || refreshToken.Length > 8192) throw new FormatException();
            return new(clientId, clientSecret, refreshToken);
        }
        catch (Exception exception) when (exception is JsonException or KeyNotFoundException or FormatException)
        {
            throw new ArgumentException(
                "Adobe Acrobat Sign credential must contain clientId, clientSecret, and refreshToken.", nameof(value));
        }
    }
}

public sealed record SalesforceSettings(string LoginBaseUri, string ApiVersion)
{
    public const string ProviderCode = "salesforce";
    public static readonly IReadOnlySet<string> SupportedRecordTypes =
        new HashSet<string>(["Account", "Contact", "Opportunity", "Case"], StringComparer.OrdinalIgnoreCase);

    public static IReadOnlyList<string> Validate(JsonElement settings, out SalesforceSettings? value)
    {
        value = null;
        var errors = new List<string>();
        if (settings.ValueKind != JsonValueKind.Object)
        {
            errors.Add("Salesforce settings must be a JSON object.");
            return errors;
        }
        var login = settings.TryGetProperty("loginBaseUri", out var loginValue) && loginValue.ValueKind == JsonValueKind.String
            ? loginValue.GetString()?.TrimEnd('/') : null;
        var version = settings.TryGetProperty("apiVersion", out var versionValue) && versionValue.ValueKind == JsonValueKind.String
            ? versionValue.GetString()?.Trim() : "v65.0";
        if (!IsTrustedSalesforceUri(login)) errors.Add("Salesforce login URL must be login.salesforce.com or test.salesforce.com over HTTPS.");
        if (string.IsNullOrWhiteSpace(version) || !System.Text.RegularExpressions.Regex.IsMatch(version, @"^v[0-9]{2,3}\.[0-9]$"))
            errors.Add("Salesforce API version must use a value such as v65.0.");
        if (errors.Count == 0) value = new(login!, version!);
        return errors;
    }

    public static bool IsTrustedSalesforceUri(string? text)
    {
        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps || !uri.IsDefaultPort) return false;
        return uri.Host.Equals("login.salesforce.com", StringComparison.OrdinalIgnoreCase) ||
               uri.Host.Equals("test.salesforce.com", StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsTrustedInstanceUri(string? text)
    {
        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps || !uri.IsDefaultPort) return false;
        return uri.Host.EndsWith(".salesforce.com", StringComparison.OrdinalIgnoreCase) ||
               uri.Host.EndsWith(".force.com", StringComparison.OrdinalIgnoreCase);
    }
}

public sealed record SalesforceClientCredential(string ClientId, string ClientSecret)
{
    public static SalesforceClientCredential Parse(string value)
    {
        try
        {
            using var document = JsonDocument.Parse(value);
            var clientId = document.RootElement.GetProperty("clientId").GetString()?.Trim();
            var clientSecret = document.RootElement.GetProperty("clientSecret").GetString();
            if (string.IsNullOrWhiteSpace(clientId) || clientId.Length > 512 ||
                string.IsNullOrWhiteSpace(clientSecret) || clientSecret.Length > 4096) throw new FormatException();
            return new(clientId, clientSecret);
        }
        catch (Exception exception) when (exception is JsonException or KeyNotFoundException or FormatException)
        {
            throw new ArgumentException("Salesforce credential must contain clientId and clientSecret.", nameof(value));
        }
    }
}

public sealed record HubSpotSettings(
    string ApiBaseUri, string ApiVersion, string ContentverseBaseUri, string? PortalId,
    bool AppCardEnabled, bool SynchronizeWorkflowStatus, int StatusSyncIntervalMinutes,
    bool StartAssignedWorkflow, string DealTriggerProperty, string TicketTriggerProperty)
{
    public const string ProviderCode = "hubspot";
    public static readonly IReadOnlySet<string> SupportedRecordTypes =
        new HashSet<string>(["Company", "Contact", "Deal", "Ticket"], StringComparer.OrdinalIgnoreCase);

    public static IReadOnlyList<string> Validate(JsonElement settings, out HubSpotSettings? value)
    {
        value = null;
        var errors = new List<string>();
        if (settings.ValueKind != JsonValueKind.Object)
        {
            errors.Add("HubSpot settings must be a JSON object.");
            return errors;
        }
        var api = Text(settings, "apiBaseUri")?.TrimEnd('/') ?? "https://api.hubapi.com";
        var version = Text(settings, "apiVersion")?.Trim() ?? "2026-03";
        var contentverse = Text(settings, "contentverseBaseUri")?.TrimEnd('/');
        var portalId = Text(settings, "portalId")?.Trim();
        var card = Boolean(settings, "appCardEnabled", false);
        var synchronize = Boolean(settings, "synchronizeWorkflowStatus", true);
        var interval = Integer(settings, "statusSyncIntervalMinutes", 5);
        var startWorkflow = Boolean(settings, "startAssignedWorkflow", false);
        var dealProperty = Text(settings, "dealTriggerProperty")?.Trim() ?? "dealstage";
        var ticketProperty = Text(settings, "ticketTriggerProperty")?.Trim() ?? "hs_pipeline_stage";
        if (!TrustedApiUri(api)) errors.Add("HubSpot API URL must be an approved HTTPS HubSpot API host.");
        if (!System.Text.RegularExpressions.Regex.IsMatch(version, @"^20[0-9]{2}-(0[1-9]|1[0-2])$"))
            errors.Add("HubSpot API version must use YYYY-MM format.");
        if (!SafeContentverseUri(contentverse)) errors.Add("A public HTTPS Contentverse base URL is required for governed links.");
        if ((card || startWorkflow) && !HubSpotId(portalId))
            errors.Add("HubSpot portal ID is required for the native app card and workflow webhooks.");
        if (interval is < 1 or > 1440) errors.Add("HubSpot workflow status synchronization must be between 1 and 1,440 minutes.");
        if (!SafeProperty(dealProperty)) errors.Add("HubSpot Deal trigger property is invalid.");
        if (!SafeProperty(ticketProperty)) errors.Add("HubSpot Ticket trigger property is invalid.");
        if (errors.Count == 0) value = new(api, version, contentverse!, portalId, card, synchronize, interval,
            startWorkflow, dealProperty, ticketProperty);
        return errors;
    }

    public static string ApiObjectType(string recordType) => recordType.ToLowerInvariant() switch
    {
        "company" => "company", "contact" => "contact", "deal" => "deal", "ticket" => "ticket",
        _ => throw new ArgumentException("Unsupported HubSpot record type.", nameof(recordType))
    };

    private static bool TrustedApiUri(string? text) => Uri.TryCreate(text, UriKind.Absolute, out var uri) &&
        uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort && string.IsNullOrEmpty(uri.UserInfo) &&
        string.IsNullOrEmpty(uri.Query) && string.IsNullOrEmpty(uri.Fragment) &&
        (uri.Host.Equals("api.hubapi.com", StringComparison.OrdinalIgnoreCase) ||
         uri.Host.Equals("api.hubspot.com", StringComparison.OrdinalIgnoreCase));
    private static bool SafeContentverseUri(string? text) => Uri.TryCreate(text, UriKind.Absolute, out var uri) &&
        uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort && string.IsNullOrEmpty(uri.UserInfo) &&
        string.IsNullOrEmpty(uri.Query) && string.IsNullOrEmpty(uri.Fragment) &&
        !uri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase) && !System.Net.IPAddress.TryParse(uri.Host, out _);
    private static string? Text(JsonElement root, string name) =>
        root.TryGetProperty(name, out var property) && property.ValueKind == JsonValueKind.String ? property.GetString() : null;
    private static bool Boolean(JsonElement root, string name, bool fallback) =>
        root.TryGetProperty(name, out var property) && property.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? property.GetBoolean() : fallback;
    private static int Integer(JsonElement root, string name, int fallback) =>
        root.TryGetProperty(name, out var property) && property.TryGetInt32(out var value) ? value : fallback;
    private static bool SafeProperty(string value) => value.Length is > 0 and <= 100 &&
        value.All(character => char.IsLetterOrDigit(character) || character is '_' or '-');
    private static bool HubSpotId(string? value) => value is { Length: > 0 and <= 30 } && value.All(char.IsDigit);
}

public sealed record HubSpotOAuthCredential(string ClientId, string ClientSecret, string RefreshToken)
{
    public static HubSpotOAuthCredential Parse(string value)
    {
        try
        {
            using var document = JsonDocument.Parse(value);
            var clientId = document.RootElement.GetProperty("clientId").GetString()?.Trim();
            var clientSecret = document.RootElement.GetProperty("clientSecret").GetString();
            var refreshToken = document.RootElement.GetProperty("refreshToken").GetString();
            if (string.IsNullOrWhiteSpace(clientId) || clientId.Length > 512 ||
                string.IsNullOrWhiteSpace(clientSecret) || clientSecret.Length > 4096 ||
                string.IsNullOrWhiteSpace(refreshToken) || refreshToken.Length > 8192) throw new FormatException();
            return new(clientId, clientSecret, refreshToken);
        }
        catch (Exception exception) when (exception is JsonException or KeyNotFoundException or FormatException)
        {
            throw new ArgumentException("HubSpot credential must contain clientId, clientSecret, and refreshToken.", nameof(value));
        }
    }
}

public sealed record QuickBooksOnlineSettings(
    string ApiBaseUri, string RealmId, string ContentverseBaseUri, int StatusSyncIntervalMinutes,
    IReadOnlyList<string> ApprovedOutcomes)
{
    public const string ProviderCode = "quickbooks-online";

    public static IReadOnlyList<string> Validate(JsonElement settings, out QuickBooksOnlineSettings? value)
    {
        value = null;
        var errors = new List<string>();
        if (settings.ValueKind != JsonValueKind.Object)
        {
            errors.Add("QuickBooks Online settings must be a JSON object.");
            return errors;
        }
        var api = Text(settings, "apiBaseUri")?.TrimEnd('/') ?? "https://quickbooks.api.intuit.com";
        var realm = Text(settings, "realmId")?.Trim();
        var contentverse = Text(settings, "contentverseBaseUri")?.TrimEnd('/');
        var interval = Integer(settings, "statusSyncIntervalMinutes", 15);
        var outcomes = new List<string>();
        if (settings.TryGetProperty("approvedOutcomes", out var configured) && configured.ValueKind == JsonValueKind.Array)
            foreach (var item in configured.EnumerateArray())
                if (item.ValueKind == JsonValueKind.String && item.GetString()?.Trim() is { Length: > 0 and <= 80 } outcome)
                    outcomes.Add(outcome);
        if (outcomes.Count == 0) outcomes.Add("Approved");
        if (!TrustedApiUri(api)) errors.Add("Select the QuickBooks Online production or sandbox Accounting API.");
        if (realm is not { Length: > 0 and <= 30 } || !realm.All(char.IsDigit)) errors.Add("QuickBooks company ID is required.");
        if (!SafeContentverseUri(contentverse)) errors.Add("A public HTTPS Contentverse base URL is required for governed links.");
        if (interval is < 1 or > 1440) errors.Add("QuickBooks status synchronization must be between 1 and 1,440 minutes.");
        if (outcomes.Count > 20 || outcomes.Distinct(StringComparer.OrdinalIgnoreCase).Count() != outcomes.Count)
            errors.Add("Approved workflow outcomes must be unique and cannot exceed 20 values.");
        if (errors.Count == 0) value = new(api, realm!, contentverse!, interval, outcomes);
        return errors;
    }

    private static bool TrustedApiUri(string text) => Uri.TryCreate(text, UriKind.Absolute, out var uri) &&
        uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort && string.IsNullOrEmpty(uri.UserInfo) &&
        string.IsNullOrEmpty(uri.Query) && string.IsNullOrEmpty(uri.Fragment) &&
        (uri.Host.Equals("quickbooks.api.intuit.com", StringComparison.OrdinalIgnoreCase) ||
         uri.Host.Equals("sandbox-quickbooks.api.intuit.com", StringComparison.OrdinalIgnoreCase));
    private static bool SafeContentverseUri(string? text) => Uri.TryCreate(text, UriKind.Absolute, out var uri) &&
        uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort && string.IsNullOrEmpty(uri.UserInfo) &&
        string.IsNullOrEmpty(uri.Query) && string.IsNullOrEmpty(uri.Fragment) &&
        !uri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase) && !System.Net.IPAddress.TryParse(uri.Host, out _);
    private static string? Text(JsonElement root, string name) =>
        root.TryGetProperty(name, out var property) && property.ValueKind == JsonValueKind.String ? property.GetString() : null;
    private static int Integer(JsonElement root, string name, int fallback) =>
        root.TryGetProperty(name, out var property) && property.TryGetInt32(out var result) ? result : fallback;
}

public sealed record QuickBooksOAuthCredential(
    string ClientId, string ClientSecret, string RefreshToken, string? WebhookVerifierToken)
{
    public static QuickBooksOAuthCredential Parse(string value)
    {
        try
        {
            using var document = JsonDocument.Parse(value);
            var root = document.RootElement;
            var clientId = root.GetProperty("clientId").GetString()?.Trim();
            var clientSecret = root.GetProperty("clientSecret").GetString();
            var refreshToken = root.GetProperty("refreshToken").GetString();
            var verifier = root.TryGetProperty("webhookVerifierToken", out var token) ? token.GetString() : null;
            if (string.IsNullOrWhiteSpace(clientId) || clientId.Length > 512 ||
                string.IsNullOrWhiteSpace(clientSecret) || clientSecret.Length > 4096 ||
                string.IsNullOrWhiteSpace(refreshToken) || refreshToken.Length > 8192 || verifier?.Length > 4096)
                throw new FormatException();
            return new(clientId, clientSecret, refreshToken, verifier);
        }
        catch (Exception exception) when (exception is JsonException or KeyNotFoundException or FormatException)
        {
            throw new ArgumentException("QuickBooks credential must contain clientId, clientSecret, and refreshToken.", nameof(value));
        }
    }
}

public sealed record BusinessCentralSettings(
    Guid MicrosoftTenantId, string Environment, Guid CompanyId, string ContentverseBaseUri,
    int StatusSyncIntervalMinutes, IReadOnlyList<string> ApprovedOutcomes)
{
    public const string ProviderCode = "business-central";
    public string ApiBaseUri => $"https://api.businesscentral.dynamics.com/v2.0/{MicrosoftTenantId:D}/{Uri.EscapeDataString(Environment)}/api/v2.0";
    public static IReadOnlyList<string> Validate(JsonElement settings, out BusinessCentralSettings? value)
    {
        value=null;var errors=new List<string>();if(settings.ValueKind!=JsonValueKind.Object){errors.Add("Business Central settings must be a JSON object.");return errors;}
        var tenant=Text(settings,"microsoftTenantId");var environment=Text(settings,"environment")?.Trim()??"Production";var company=Text(settings,"companyId");
        var contentverse=Text(settings,"contentverseBaseUri")?.TrimEnd('/');var interval=Integer(settings,"statusSyncIntervalMinutes",15);
        var outcomes=new List<string>();if(settings.TryGetProperty("approvedOutcomes",out var configured)&&configured.ValueKind==JsonValueKind.Array)foreach(var item in configured.EnumerateArray())if(item.ValueKind==JsonValueKind.String&&item.GetString()?.Trim() is {Length:>0 and <=80} outcome)outcomes.Add(outcome);if(outcomes.Count==0)outcomes.Add("Approved");
        if(!Guid.TryParse(tenant,out var tenantId)||tenantId==Guid.Empty)errors.Add("Microsoft Entra tenant ID is required.");
        if(environment.Length is <1 or >100||!environment.All(c=>char.IsLetterOrDigit(c)||c is '-' or '_' or ' '))errors.Add("Business Central environment name is invalid.");
        if(!Guid.TryParse(company,out var companyId)||companyId==Guid.Empty)errors.Add("Business Central company ID is required.");
        if(!SafeUri(contentverse))errors.Add("A public HTTPS Contentverse base URL is required.");if(interval is <1 or >1440)errors.Add("Status synchronization must be between 1 and 1,440 minutes.");
        if(errors.Count==0)value=new(tenantId,environment,companyId,contentverse!,interval,outcomes);return errors;
    }
    private static bool SafeUri(string? text)=>Uri.TryCreate(text,UriKind.Absolute,out var uri)&&uri.Scheme==Uri.UriSchemeHttps&&uri.IsDefaultPort&&string.IsNullOrEmpty(uri.UserInfo)&&string.IsNullOrEmpty(uri.Query)&&string.IsNullOrEmpty(uri.Fragment)&&!uri.Host.Equals("localhost",StringComparison.OrdinalIgnoreCase)&&!System.Net.IPAddress.TryParse(uri.Host,out _);
    private static string? Text(JsonElement root,string name)=>root.TryGetProperty(name,out var p)&&p.ValueKind==JsonValueKind.String?p.GetString():null;
    private static int Integer(JsonElement root,string name,int fallback)=>root.TryGetProperty(name,out var p)&&p.TryGetInt32(out var result)?result:fallback;
}

public sealed record BusinessCentralCredential(string ClientId,string ClientSecret)
{
    public static BusinessCentralCredential Parse(string value){try{using var json=JsonDocument.Parse(value);var id=json.RootElement.GetProperty("clientId").GetString()?.Trim();var secret=json.RootElement.GetProperty("clientSecret").GetString();if(string.IsNullOrWhiteSpace(id)||id.Length>512||string.IsNullOrWhiteSpace(secret)||secret.Length>4096)throw new FormatException();return new(id,secret);}catch(Exception ex)when(ex is JsonException or KeyNotFoundException or FormatException){throw new ArgumentException("Business Central credential must contain clientId and clientSecret.",nameof(value));}}
}

public sealed record NetSuiteSettings(
    string AccountId, string ContentverseBaseUri, int StatusSyncIntervalMinutes,
    IReadOnlyList<string> ApprovedOutcomes)
{
    public const string ProviderCode = "netsuite";
    public string HostAccountId => AccountId.ToLowerInvariant().Replace('_', '-');
    public string ApiBaseUri => $"https://{HostAccountId}.suitetalk.api.netsuite.com/services/rest";
    public static IReadOnlyList<string> Validate(JsonElement settings,out NetSuiteSettings? value)
    {
        value=null;var errors=new List<string>();if(settings.ValueKind!=JsonValueKind.Object){errors.Add("NetSuite settings must be a JSON object.");return errors;}
        var account=Text(settings,"accountId")?.Trim().ToUpperInvariant();var contentverse=Text(settings,"contentverseBaseUri")?.TrimEnd('/');var interval=Integer(settings,"statusSyncIntervalMinutes",15);
        var outcomes=new List<string>();if(settings.TryGetProperty("approvedOutcomes",out var configured)&&configured.ValueKind==JsonValueKind.Array)foreach(var item in configured.EnumerateArray())if(item.ValueKind==JsonValueKind.String&&item.GetString()?.Trim() is {Length:>0 and <=80} outcome)outcomes.Add(outcome);if(outcomes.Count==0)outcomes.Add("Approved");
        if(account is not {Length:>0 and <=30}||!System.Text.RegularExpressions.Regex.IsMatch(account,@"^[A-Z0-9]+(?:_[A-Z0-9]+)?$"))errors.Add("NetSuite account ID is invalid.");
        if(!SafeUri(contentverse))errors.Add("A public HTTPS Contentverse base URL is required.");if(interval is <1 or >1440)errors.Add("Status synchronization must be between 1 and 1,440 minutes.");
        if(outcomes.Count>20||outcomes.Distinct(StringComparer.OrdinalIgnoreCase).Count()!=outcomes.Count)errors.Add("Approved outcomes must be unique and cannot exceed 20 values.");
        if(errors.Count==0)value=new(account!,contentverse!,interval,outcomes);return errors;
    }
    private static bool SafeUri(string? text)=>Uri.TryCreate(text,UriKind.Absolute,out var uri)&&uri.Scheme==Uri.UriSchemeHttps&&uri.IsDefaultPort&&string.IsNullOrEmpty(uri.UserInfo)&&string.IsNullOrEmpty(uri.Query)&&string.IsNullOrEmpty(uri.Fragment)&&!uri.Host.Equals("localhost",StringComparison.OrdinalIgnoreCase)&&!System.Net.IPAddress.TryParse(uri.Host,out _);
    private static string? Text(JsonElement root,string name)=>root.TryGetProperty(name,out var p)&&p.ValueKind==JsonValueKind.String?p.GetString():null;
    private static int Integer(JsonElement root,string name,int fallback)=>root.TryGetProperty(name,out var p)&&p.TryGetInt32(out var result)?result:fallback;
}

public sealed record NetSuiteM2MCredential(string ClientId,string CertificateId,string PrivateKeyPem)
{
    public static NetSuiteM2MCredential Parse(string value){try{using var json=JsonDocument.Parse(value);var id=json.RootElement.GetProperty("clientId").GetString()?.Trim();var certificate=json.RootElement.GetProperty("certificateId").GetString()?.Trim();var key=json.RootElement.GetProperty("privateKeyPem").GetString();if(string.IsNullOrWhiteSpace(id)||id.Length>512||string.IsNullOrWhiteSpace(certificate)||certificate.Length>512||string.IsNullOrWhiteSpace(key)||key.Length>32768||!key.Contains("PRIVATE KEY",StringComparison.Ordinal))throw new FormatException();return new(id,certificate,key);}catch(Exception ex)when(ex is JsonException or KeyNotFoundException or FormatException){throw new ArgumentException("NetSuite credential must contain clientId, certificateId, and privateKeyPem.",nameof(value));}}
}

public sealed record XeroSettings(
    string ContentverseBaseUri, int StatusSyncIntervalMinutes, IReadOnlyList<string> ApprovedOutcomes, string LineAmountType)
{
    public const string ProviderCode = "xero";
    public const string ApiBaseUri = "https://api.xero.com/api.xro/2.0";
    public static IReadOnlyList<string> Validate(JsonElement settings, out XeroSettings? value)
    {
        value = null; var errors = new List<string>();
        if (settings.ValueKind != JsonValueKind.Object) { errors.Add("Xero settings must be a JSON object."); return errors; }
        var contentverse = Text(settings, "contentverseBaseUri")?.TrimEnd('/');
        var interval = Integer(settings, "statusSyncIntervalMinutes", 15);
        var lineAmountType = Text(settings, "lineAmountType")?.Trim() ?? "Inclusive";
        var outcomes = new List<string>();
        if (settings.TryGetProperty("approvedOutcomes", out var configured) && configured.ValueKind == JsonValueKind.Array)
            foreach (var item in configured.EnumerateArray())
                if (item.ValueKind == JsonValueKind.String && item.GetString()?.Trim() is { Length: > 0 and <= 80 } outcome) outcomes.Add(outcome);
        if (outcomes.Count == 0) outcomes.Add("Approved");
        if (!SafeUri(contentverse)) errors.Add("A public HTTPS Contentverse base URL is required.");
        if (interval is < 1 or > 1440) errors.Add("Status synchronization must be between 1 and 1,440 minutes.");
        if (lineAmountType is not ("Inclusive" or "Exclusive" or "NoTax")) errors.Add("Select a supported Xero line amount type.");
        if (outcomes.Count > 20 || outcomes.Distinct(StringComparer.OrdinalIgnoreCase).Count() != outcomes.Count) errors.Add("Approved outcomes must be unique and cannot exceed 20 values.");
        if (errors.Count == 0) value = new(contentverse!, interval, outcomes, lineAmountType); return errors;
    }
    private static bool SafeUri(string? text) => Uri.TryCreate(text, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort && string.IsNullOrEmpty(uri.UserInfo) && string.IsNullOrEmpty(uri.Query) && string.IsNullOrEmpty(uri.Fragment) && !uri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase) && !System.Net.IPAddress.TryParse(uri.Host, out _);
    private static string? Text(JsonElement root, string name) => root.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;
    private static int Integer(JsonElement root, string name, int fallback) => root.TryGetProperty(name, out var p) && p.TryGetInt32(out var result) ? result : fallback;
}

public sealed record XeroCustomConnectionCredential(string ClientId, string ClientSecret)
{
    public static XeroCustomConnectionCredential Parse(string value)
    {
        try { using var json = JsonDocument.Parse(value); var id = json.RootElement.GetProperty("clientId").GetString()?.Trim(); var secret = json.RootElement.GetProperty("clientSecret").GetString(); if (string.IsNullOrWhiteSpace(id) || id.Length > 512 || string.IsNullOrWhiteSpace(secret) || secret.Length > 4096) throw new FormatException(); return new(id, secret); }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or FormatException) { throw new ArgumentException("Xero Custom Connection credential must contain clientId and clientSecret.", nameof(value)); }
    }
}

public sealed record SageIntacctSettings(string CompanyId,string? EntityId,string LocationId,string ContentverseBaseUri,int StatusSyncIntervalMinutes,IReadOnlyList<string> ApprovedOutcomes)
{
    public const string ProviderCode="sage-intacct";public const string GatewayUri="https://api.intacct.com/ia/xml/xmlgw.phtml";
    public static IReadOnlyList<string> Validate(JsonElement settings,out SageIntacctSettings? value){value=null;var e=new List<string>();if(settings.ValueKind!=JsonValueKind.Object){e.Add("Sage Intacct settings must be a JSON object.");return e;}var company=Text(settings,"companyId")?.Trim();var entity=Text(settings,"entityId")?.Trim();var location=Text(settings,"locationId")?.Trim();var uri=Text(settings,"contentverseBaseUri")?.TrimEnd('/');var interval=Integer(settings,"statusSyncIntervalMinutes",15);var outcomes=new List<string>();if(settings.TryGetProperty("approvedOutcomes",out var a)&&a.ValueKind==JsonValueKind.Array)foreach(var x in a.EnumerateArray())if(x.ValueKind==JsonValueKind.String&&x.GetString()?.Trim() is {Length:>0 and <=80} o)outcomes.Add(o);if(outcomes.Count==0)outcomes.Add("Approved");if(!SafeCode(company,100))e.Add("Sage Intacct company ID is invalid.");if(entity is not null&&!SafeCode(entity,100))e.Add("Sage Intacct entity ID is invalid.");if(!SafeCode(location,100))e.Add("Sage Intacct posting location ID is required.");if(!SafeUri(uri))e.Add("A public HTTPS Contentverse base URL is required.");if(interval is <1 or >1440)e.Add("Status synchronization must be between 1 and 1,440 minutes.");if(outcomes.Count>20||outcomes.Distinct(StringComparer.OrdinalIgnoreCase).Count()!=outcomes.Count)e.Add("Approved outcomes must be unique and cannot exceed 20 values.");if(e.Count==0)value=new(company!,string.IsNullOrWhiteSpace(entity)?null:entity,location!,uri!,interval,outcomes);return e;}
    public static bool SafeCode(string? x,int max)=>!string.IsNullOrWhiteSpace(x)&&x.Length<=max&&x.All(c=>!char.IsControl(c)&&c is not '<' and not '>');
    private static bool SafeUri(string? x)=>Uri.TryCreate(x,UriKind.Absolute,out var u)&&u.Scheme==Uri.UriSchemeHttps&&u.IsDefaultPort&&string.IsNullOrEmpty(u.UserInfo)&&string.IsNullOrEmpty(u.Query)&&string.IsNullOrEmpty(u.Fragment)&&!u.Host.Equals("localhost",StringComparison.OrdinalIgnoreCase)&&!System.Net.IPAddress.TryParse(u.Host,out _);
    private static string?Text(JsonElement r,string n)=>r.TryGetProperty(n,out var p)&&p.ValueKind==JsonValueKind.String?p.GetString():null;private static int Integer(JsonElement r,string n,int f)=>r.TryGetProperty(n,out var p)&&p.TryGetInt32(out var v)?v:f;
}
public sealed record SageIntacctCredential(string SenderId,string SenderPassword,string UserId,string UserPassword)
{
    public static SageIntacctCredential Parse(string value){try{using var j=JsonDocument.Parse(value);var s=j.RootElement.GetProperty("senderId").GetString()?.Trim();var sp=j.RootElement.GetProperty("senderPassword").GetString();var u=j.RootElement.GetProperty("userId").GetString()?.Trim();var up=j.RootElement.GetProperty("userPassword").GetString();if(!SageIntacctSettings.SafeCode(s,200)||string.IsNullOrWhiteSpace(sp)||sp.Length>4096||!SageIntacctSettings.SafeCode(u,200)||string.IsNullOrWhiteSpace(up)||up.Length>4096)throw new FormatException();return new(s!,sp,u!,up);}catch(Exception ex)when(ex is JsonException or KeyNotFoundException or FormatException){throw new ArgumentException("Sage Intacct credential must contain senderId, senderPassword, userId, and userPassword.",nameof(value));}}
}

public sealed record SapSettings(
    string ServiceBaseUri, string AttachmentEntityPath, IReadOnlyDictionary<string, string> ObjectTypeMappings)
{
    public const string ProviderCode = "sap";
    public static readonly IReadOnlyList<string> LogicalObjectTypes =
        ["SupplierInvoice", "PurchaseOrder", "BusinessPartner", "MaterialDocument"];

    public static IReadOnlyList<string> Validate(JsonElement settings, out SapSettings? value)
    {
        value = null;
        var errors = new List<string>();
        if (settings.ValueKind != JsonValueKind.Object)
        {
            errors.Add("SAP settings must be a JSON object.");
            return errors;
        }
        var baseUri = Text(settings, "serviceBaseUri")?.TrimEnd('/');
        var entityPath = Text(settings, "attachmentEntityPath")?.Trim('/') ?? "AttachmentContentSet";
        if (!SafeServiceUri(baseUri)) errors.Add("SAP service base URL must be an approved HTTPS OData service URL.");
        if (!SafePath(entityPath)) errors.Add("SAP attachment entity path is invalid.");
        var mappings = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (settings.TryGetProperty("objectTypeMappings", out var mappingValue) && mappingValue.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in mappingValue.EnumerateObject())
                if (LogicalObjectTypes.Contains(property.Name, StringComparer.OrdinalIgnoreCase) &&
                    property.Value.ValueKind == JsonValueKind.String && SafeObjectType(property.Value.GetString()))
                    mappings[property.Name] = property.Value.GetString()!.Trim();
        }
        foreach (var type in LogicalObjectTypes)
            if (!mappings.ContainsKey(type)) errors.Add($"Map the {type} logical type to an SAP business object type.");
        if (errors.Count == 0) value = new(baseUri!, entityPath, mappings);
        return errors;
    }

    public static bool SafeObjectKey(string? value) => !string.IsNullOrWhiteSpace(value) && value.Length <= 100 &&
        value.All(character => char.IsLetterOrDigit(character) || character is '-' or '_' or '.' or '/');
    private static bool SafeObjectType(string? value) => !string.IsNullOrWhiteSpace(value) && value.Length <= 40 &&
        value.All(character => char.IsLetterOrDigit(character) || character is '-' or '_' or '.');
    private static bool SafePath(string value) => value.Length is > 0 and <= 200 && !value.Contains("..", StringComparison.Ordinal) &&
        !value.Contains('?') && !value.Contains('#') && value.All(character => !char.IsControl(character));
    private static bool SafeServiceUri(string? text)
    {
        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps ||
            uri.UserInfo.Length > 0 || uri.Query.Length > 0 || uri.Fragment.Length > 0 ||
            (!uri.IsDefaultPort && uri.Port != 8443) || uri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase)) return false;
        return uri.AbsolutePath.Contains("/sap/opu/odata/", StringComparison.OrdinalIgnoreCase);
    }
    private static string? Text(JsonElement root, string name) =>
        root.TryGetProperty(name, out var property) && property.ValueKind == JsonValueKind.String ? property.GetString() : null;
}

public sealed record SapServiceCredential(string Username, string Password)
{
    public static SapServiceCredential Parse(string value)
    {
        try
        {
            using var document = JsonDocument.Parse(value);
            var username = document.RootElement.GetProperty("username").GetString()?.Trim();
            var password = document.RootElement.GetProperty("password").GetString();
            if (string.IsNullOrWhiteSpace(username) || username.Length > 255 || username.Any(char.IsControl) ||
                string.IsNullOrWhiteSpace(password) || password.Length > 4096) throw new FormatException();
            return new(username, password);
        }
        catch (Exception exception) when (exception is JsonException or KeyNotFoundException or FormatException)
        {
            throw new ArgumentException("SAP credential must contain username and password.", nameof(value));
        }
    }
}

public sealed record PowerAutomateSettings(
    IReadOnlyList<string> EventTypes,
    IReadOnlyList<string> EnabledActions,
    int DeliveryIntervalMinutes,
    int MaximumEventsPerRun,
    bool IncludeMetadata,
    string? ContentverseBaseUri)
{
    public const string ProviderCode = "power-automate";
    public static readonly IReadOnlySet<string> SupportedEventTypes = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "document.created", "document_version.created", "document.archived", "document.restored",
        "document.organization_changed", "workflow.instance_started", "workflow.task_completed",
        "workflow.task_reassigned", "workflow.task_signed", "workflow.instance_terminated",
        "workflow.instance_cancelled", "capture.session_completed"
    };
    public static readonly IReadOnlySet<string> SupportedActions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "get-document-status", "start-workflow", "create-document-link"
    };

    public static IReadOnlyList<string> Validate(JsonElement settings, out PowerAutomateSettings? value)
    {
        value = null;
        var errors = new List<string>();
        if (settings.ValueKind != JsonValueKind.Object)
        {
            errors.Add("Power Automate settings must be a JSON object.");
            return errors;
        }
        var events = Strings(settings, "eventTypes");
        var actions = Strings(settings, "enabledActions");
        var interval = Integer(settings, "deliveryIntervalMinutes", 1);
        var maximum = Integer(settings, "maximumEventsPerRun", 50);
        var includeMetadata = Boolean(settings, "includeMetadata", true);
        var baseUri = Text(settings, "contentverseBaseUri")?.TrimEnd('/');
        if (events.Count == 0) errors.Add("Select at least one Power Automate event type.");
        if (events.Any(item => !SupportedEventTypes.Contains(item))) errors.Add("Power Automate contains an unsupported event type.");
        if (actions.Any(item => !SupportedActions.Contains(item))) errors.Add("Power Automate contains an unsupported action.");
        if (interval is < 1 or > 1440) errors.Add("Power Automate delivery interval must be between 1 and 1440 minutes.");
        if (maximum is < 1 or > 100) errors.Add("Power Automate events per run must be between 1 and 100.");
        if (baseUri is not null && (!Uri.TryCreate(baseUri, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps ||
            !string.IsNullOrEmpty(uri.UserInfo) || !string.IsNullOrEmpty(uri.Fragment)))
            errors.Add("Contentverse base URL must be an absolute HTTPS URL.");
        if (errors.Count == 0) value = new(events, actions, interval, maximum, includeMetadata, baseUri);
        return errors;
    }

    private static string? Text(JsonElement root, string name) => root.TryGetProperty(name, out var property) &&
        property.ValueKind == JsonValueKind.String ? property.GetString() : null;
    private static int Integer(JsonElement root, string name, int fallback) => root.TryGetProperty(name, out var property) &&
        property.TryGetInt32(out var result) ? result : fallback;
    private static bool Boolean(JsonElement root, string name, bool fallback) => root.TryGetProperty(name, out var property) &&
        property.ValueKind is JsonValueKind.True or JsonValueKind.False ? property.GetBoolean() : fallback;
    private static IReadOnlyList<string> Strings(JsonElement root, string name) => root.TryGetProperty(name, out var property) &&
        property.ValueKind == JsonValueKind.Array
        ? property.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.String)
            .Select(item => item.GetString()?.Trim()).Where(item => !string.IsNullOrWhiteSpace(item))
            .Select(item => item!).Distinct(StringComparer.OrdinalIgnoreCase).Take(50).ToArray()
        : [];
}

public sealed record PowerAutomateCredential(string WebhookUrl, string SignatureSecret, string ActionSecret)
{
    public static PowerAutomateCredential Parse(string value)
    {
        try
        {
            using var document = JsonDocument.Parse(value);
            var root = document.RootElement;
            var webhookUrl = root.GetProperty("webhookUrl").GetString()?.Trim();
            var signatureSecret = root.GetProperty("signatureSecret").GetString();
            var actionSecret = root.TryGetProperty("actionSecret", out var action) && action.ValueKind == JsonValueKind.String
                ? action.GetString() : signatureSecret;
            if (!Uri.TryCreate(webhookUrl, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps ||
                !string.IsNullOrEmpty(uri.UserInfo) || !string.IsNullOrEmpty(uri.Fragment) || webhookUrl!.Length > 8192 ||
                string.IsNullOrWhiteSpace(signatureSecret) || signatureSecret.Length is < 32 or > 4096 ||
                string.IsNullOrWhiteSpace(actionSecret) || actionSecret.Length is < 32 or > 4096)
                throw new FormatException();
            return new(webhookUrl, signatureSecret, actionSecret);
        }
        catch (Exception exception) when (exception is JsonException or KeyNotFoundException or FormatException)
        {
            throw new ArgumentException(
                "Power Automate credential must contain webhookUrl and a signatureSecret of at least 32 characters; actionSecret is optional.",
                nameof(value));
        }
    }
}
