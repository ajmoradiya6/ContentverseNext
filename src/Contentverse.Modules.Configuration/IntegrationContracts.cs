namespace Contentverse.Modules.Configuration;

public interface IInsuranceConnectorCertificationRepository
{
    ValueTask<IReadOnlyList<InsuranceConnectorAdapter>> ListAsync(
        string tenantId, CancellationToken cancellationToken = default);
    ValueTask<InsuranceConnectorAdapter?> FindAsync(
        string tenantId, Guid adapterId, CancellationToken cancellationToken = default);
    ValueTask<IReadOnlyList<InsuranceConnectorCertificationEvent>> ListEventsAsync(
        string tenantId, Guid adapterId, CancellationToken cancellationToken = default);
    ValueTask<IReadOnlyList<InsuranceConnectorComplianceAssessment>> AssessComplianceAsync(
        string tenantId, CancellationToken cancellationToken = default);
    ValueTask<InsuranceConnectorAdapter> SaveDraftAsync(
        SaveInsuranceConnectorAdapterCommand command, CancellationToken cancellationToken = default);
    ValueTask<InsuranceConnectorAdapter> CertifyAsync(
        CertifyInsuranceConnectorAdapterCommand command, CancellationToken cancellationToken = default);
    ValueTask<InsuranceConnectorAdapter> ActivateAsync(
        ActivateInsuranceConnectorAdapterCommand command, CancellationToken cancellationToken = default);
    ValueTask<InsuranceConnectorAdapter> SuspendAsync(
        string tenantId, Guid adapterId, long expectedVersion, string reason, string userId,
        CancellationToken cancellationToken = default);
}

public interface IIntegrationConnectionRepository
{
    ValueTask<IReadOnlyList<IntegrationConnection>> ListAsync(
        string tenantId,
        CancellationToken cancellationToken = default);

    ValueTask<IntegrationConnection?> FindAsync(
        string tenantId,
        Guid connectionId,
        CancellationToken cancellationToken = default);

    ValueTask<IntegrationConnection?> FindByIdAsync(
        Guid connectionId,
        CancellationToken cancellationToken = default);

    ValueTask<IntegrationConnection?> FindActiveByProviderSettingAsync(
        string providerCode,
        string settingName,
        string settingValue,
        CancellationToken cancellationToken = default);

    ValueTask<IntegrationConnection> SaveAsync(
        SaveIntegrationConnectionCommand command,
        CancellationToken cancellationToken = default);

    ValueTask<IntegrationConnection?> ClaimDueAsync(
        string providerCode, string workerId, TimeSpan leaseDuration, DateTimeOffset now,
        CancellationToken cancellationToken = default);

    ValueTask CompleteRunAsync(
        string tenantId, Guid connectionId, string workerId, Guid executionId, bool succeeded, bool hasMore,
        string? continuationCursor, string? error, DateTimeOffset nextRunAt,
        CancellationToken cancellationToken = default);

    ValueTask<bool> RequestRunAsync(
        string tenantId, Guid connectionId, string actorUserId,
        CancellationToken cancellationToken = default);

    ValueTask RecordTestAsync(
        string tenantId, Guid connectionId, bool succeeded, string? error, string actorUserId,
        CancellationToken cancellationToken = default);
}

public interface IExternalSignatureRepository
{
    ValueTask<ExternalSignatureEnvelope> CreateAsync(CreateExternalSignatureEnvelopeCommand command, CancellationToken cancellationToken = default);
    ValueTask<IReadOnlyList<ExternalSignatureEnvelope>> ListForDocumentAsync(string tenantId, Guid documentId, CancellationToken cancellationToken = default);
    ValueTask<ExternalSignatureEnvelope?> FindAsync(string tenantId, Guid envelopeRequestId, CancellationToken cancellationToken = default);
    ValueTask<ExternalSignatureEnvelope?> ClaimDueAsync(string providerCode, string workerId, TimeSpan leaseDuration, DateTimeOffset now, CancellationToken cancellationToken = default);
    ValueTask MarkSentAsync(Guid envelopeRequestId, string workerId, Guid leaseId, int expectedAttempt, string externalEnvelopeId, DateTimeOffset nextCheckAt, CancellationToken cancellationToken = default);
    ValueTask MarkRemoteStatusAsync(Guid connectionId, string externalEnvelopeId, ExternalSignatureStatus status, string? statusDetail, DateTimeOffset occurredAt, string? workerId, Guid? leaseId, int? expectedAttempt, CancellationToken cancellationToken = default);
    ValueTask MarkReturnedAsync(Guid envelopeRequestId, string workerId, Guid leaseId, int expectedAttempt, Guid signedVersionId, DateTimeOffset completedAt, CancellationToken cancellationToken = default);
    ValueTask ScheduleRetryAsync(Guid envelopeRequestId, string workerId, Guid leaseId, int expectedAttempt, string errorCode, string errorMessage, DateTimeOffset nextAttemptAt, bool terminal, CancellationToken cancellationToken = default);
}

public interface ISalesforceDocumentLinkRepository
{
    ValueTask<SalesforceDocumentLink> CreateAsync(CreateSalesforceDocumentLinkCommand command, CancellationToken cancellationToken = default);
    ValueTask<IReadOnlyList<SalesforceDocumentLink>> ListForDocumentAsync(string tenantId, Guid documentId, CancellationToken cancellationToken = default);
    ValueTask<SalesforceDocumentLink?> ClaimDueAsync(string workerId, TimeSpan leaseDuration, DateTimeOffset now, CancellationToken cancellationToken = default);
    ValueTask MarkPublishedAsync(string tenantId, Guid linkRequestId, string workerId, int expectedAttempt,
        string contentVersionId, string contentDocumentId, DateTimeOffset completedAt,
        CancellationToken cancellationToken = default);
    ValueTask ScheduleRetryAsync(string tenantId, Guid linkRequestId, string workerId, int expectedAttempt,
        string errorCode, string errorMessage, DateTimeOffset nextAttemptAt, bool terminal,
        CancellationToken cancellationToken = default);
}

public interface IHubSpotDocumentLinkRepository
{
    ValueTask<HubSpotDocumentLink> CreateAsync(CreateHubSpotDocumentLinkCommand command, CancellationToken cancellationToken = default);
    ValueTask<IReadOnlyList<HubSpotDocumentLink>> ListForDocumentAsync(string tenantId, Guid documentId, CancellationToken cancellationToken = default);
    ValueTask<HubSpotDocumentLink?> ClaimDueAsync(string workerId, TimeSpan leaseDuration, DateTimeOffset now, CancellationToken cancellationToken = default);
    ValueTask<IReadOnlyList<HubSpotDocumentLink>> ListForRecordAsync(string tenantId, Guid connectionId, string recordType, string recordId, CancellationToken cancellationToken = default);
    ValueTask<HubSpotDocumentLink?> ClaimStatusSyncDueAsync(string workerId, TimeSpan leaseDuration, DateTimeOffset now, CancellationToken cancellationToken = default);
    ValueTask MarkNoteCreatedAsync(string tenantId, Guid linkRequestId, string workerId, int expectedAttempt,
        string noteId, CancellationToken cancellationToken = default);
    ValueTask MarkPublishedAsync(string tenantId, Guid linkRequestId, string workerId, int expectedAttempt,
        string noteId, string documentUri, string statusSnapshot, DateTimeOffset nextSyncAt,
        DateTimeOffset completedAt, CancellationToken cancellationToken = default);
    ValueTask MarkStatusSynchronizedAsync(string tenantId, Guid linkRequestId, string workerId,
        string statusSnapshot, DateTimeOffset nextSyncAt, CancellationToken cancellationToken = default);
    ValueTask ScheduleStatusSyncRetryAsync(string tenantId, Guid linkRequestId, string workerId,
        DateTimeOffset nextSyncAt, CancellationToken cancellationToken = default);
    ValueTask ScheduleRetryAsync(string tenantId, Guid linkRequestId, string workerId, int expectedAttempt,
        string errorCode, string errorMessage, DateTimeOffset nextAttemptAt, bool terminal,
        CancellationToken cancellationToken = default);
}

public interface IHubSpotWebhookEventRepository
{
    ValueTask<bool> EnqueueAsync(CreateHubSpotWebhookEventCommand command, CancellationToken cancellationToken = default);
    ValueTask<HubSpotWebhookEvent?> ClaimDueAsync(string workerId, TimeSpan leaseDuration, DateTimeOffset now, CancellationToken cancellationToken = default);
    ValueTask MarkCompletedAsync(string tenantId, Guid webhookEventId, string workerId, int expectedAttempt,
        DateTimeOffset completedAt, CancellationToken cancellationToken = default);
    ValueTask ScheduleRetryAsync(string tenantId, Guid webhookEventId, string workerId, int expectedAttempt,
        string errorCode, string errorMessage, DateTimeOffset nextAttemptAt, bool terminal,
        CancellationToken cancellationToken = default);
}

public interface IQuickBooksBillLinkRepository
{
    ValueTask<QuickBooksBillLink> CreateAsync(CreateQuickBooksBillLinkCommand command, CancellationToken cancellationToken = default);
    ValueTask<IReadOnlyList<QuickBooksBillLink>> ListForDocumentAsync(string tenantId, Guid documentId, CancellationToken cancellationToken = default);
    ValueTask<QuickBooksBillLink?> ClaimDueAsync(string workerId, TimeSpan leaseDuration, DateTimeOffset now, CancellationToken cancellationToken = default);
    ValueTask<QuickBooksBillLink?> ClaimStatusSyncDueAsync(string workerId, TimeSpan leaseDuration, DateTimeOffset now, CancellationToken cancellationToken = default);
    ValueTask MarkPublishedAsync(string tenantId, Guid linkRequestId, string workerId, int expectedAttempt,
        string externalBillId, string syncToken, decimal balance,
        decimal totalAmount, QuickBooksPaymentStatus paymentStatus, string documentUri, DateTimeOffset nextSyncAt,
        DateTimeOffset completedAt, CancellationToken cancellationToken = default);
    ValueTask MarkStatusSynchronizedAsync(string tenantId, Guid linkRequestId, string workerId,
        string? syncToken, decimal? balance,
        decimal? totalAmount, QuickBooksPaymentStatus paymentStatus, DateTimeOffset nextSyncAt,
        CancellationToken cancellationToken = default);
    ValueTask RequestStatusSyncAsync(string tenantId, Guid connectionId, IReadOnlyCollection<string> externalBillIds,
        CancellationToken cancellationToken = default);
    ValueTask ScheduleStatusSyncRetryAsync(string tenantId, Guid linkRequestId, string workerId,
        string errorCode, string errorMessage,
        DateTimeOffset nextSyncAt, CancellationToken cancellationToken = default);
    ValueTask ScheduleRetryAsync(string tenantId, Guid linkRequestId, string workerId, int expectedAttempt,
        string errorCode, string errorMessage,
        DateTimeOffset nextAttemptAt, bool terminal, CancellationToken cancellationToken = default);
}
public interface IBusinessCentralInvoiceLinkRepository
{
    ValueTask<BusinessCentralInvoiceLink> CreateAsync(CreateBusinessCentralInvoiceLinkCommand command,CancellationToken cancellationToken=default);
    ValueTask<IReadOnlyList<BusinessCentralInvoiceLink>> ListForDocumentAsync(string tenantId,Guid documentId,CancellationToken cancellationToken=default);
    ValueTask<BusinessCentralInvoiceLink?> ClaimDueAsync(string workerId,TimeSpan leaseDuration,DateTimeOffset now,CancellationToken cancellationToken=default);
    ValueTask<BusinessCentralInvoiceLink?> ClaimStatusSyncDueAsync(string workerId,TimeSpan leaseDuration,DateTimeOffset now,CancellationToken cancellationToken=default);
    ValueTask MarkPublishedAsync(string tenantId,Guid linkRequestId,string workerId,int expectedAttempt,Guid externalInvoiceId,string? externalNumber,string remoteStatus,QuickBooksPaymentStatus paymentStatus,string documentUri,DateTimeOffset nextSyncAt,DateTimeOffset completedAt,CancellationToken cancellationToken=default);
    ValueTask MarkStatusSynchronizedAsync(string tenantId,Guid linkRequestId,string workerId,string? externalNumber,string remoteStatus,QuickBooksPaymentStatus paymentStatus,DateTimeOffset nextSyncAt,CancellationToken cancellationToken=default);
    ValueTask ScheduleStatusSyncRetryAsync(string tenantId,Guid linkRequestId,string workerId,string errorCode,string errorMessage,DateTimeOffset nextSyncAt,CancellationToken cancellationToken=default);
    ValueTask ScheduleRetryAsync(string tenantId,Guid linkRequestId,string workerId,int expectedAttempt,string errorCode,string errorMessage,DateTimeOffset nextAttemptAt,bool terminal,CancellationToken cancellationToken=default);
}
public interface INetSuiteVendorBillLinkRepository
{
    ValueTask<NetSuiteVendorBillLink> CreateAsync(CreateNetSuiteVendorBillLinkCommand command,CancellationToken cancellationToken=default);
    ValueTask<IReadOnlyList<NetSuiteVendorBillLink>> ListForDocumentAsync(string tenantId,Guid documentId,CancellationToken cancellationToken=default);
    ValueTask<NetSuiteVendorBillLink?> ClaimDueAsync(string workerId,TimeSpan leaseDuration,DateTimeOffset now,CancellationToken cancellationToken=default);
    ValueTask<NetSuiteVendorBillLink?> ClaimStatusSyncDueAsync(string workerId,TimeSpan leaseDuration,DateTimeOffset now,CancellationToken cancellationToken=default);
    ValueTask MarkPublishedAsync(string tenantId,Guid linkRequestId,string workerId,int expectedAttempt,long externalBillId,string? externalNumber,string remoteStatus,QuickBooksPaymentStatus paymentStatus,decimal? balance,decimal? totalAmount,string documentUri,DateTimeOffset nextSyncAt,DateTimeOffset completedAt,CancellationToken cancellationToken=default);
    ValueTask MarkStatusSynchronizedAsync(string tenantId,Guid linkRequestId,string workerId,string? externalNumber,string remoteStatus,QuickBooksPaymentStatus paymentStatus,decimal? balance,decimal? totalAmount,DateTimeOffset nextSyncAt,CancellationToken cancellationToken=default);
    ValueTask ScheduleStatusSyncRetryAsync(string tenantId,Guid linkRequestId,string workerId,string errorCode,string errorMessage,DateTimeOffset nextSyncAt,CancellationToken cancellationToken=default);
    ValueTask ScheduleRetryAsync(string tenantId,Guid linkRequestId,string workerId,int expectedAttempt,string errorCode,string errorMessage,DateTimeOffset nextAttemptAt,bool terminal,CancellationToken cancellationToken=default);
}
public interface IXeroBillLinkRepository
{
    ValueTask<XeroBillLink> CreateAsync(CreateXeroBillLinkCommand command,CancellationToken cancellationToken=default);
    ValueTask<IReadOnlyList<XeroBillLink>> ListForDocumentAsync(string tenantId,Guid documentId,CancellationToken cancellationToken=default);
    ValueTask<XeroBillLink?> ClaimDueAsync(string workerId,TimeSpan leaseDuration,DateTimeOffset now,CancellationToken cancellationToken=default);
    ValueTask<XeroBillLink?> ClaimStatusSyncDueAsync(string workerId,TimeSpan leaseDuration,DateTimeOffset now,CancellationToken cancellationToken=default);
    ValueTask MarkPublishedAsync(string tenantId,Guid linkRequestId,string workerId,int expectedAttempt,Guid externalInvoiceId,string? externalNumber,string remoteStatus,QuickBooksPaymentStatus paymentStatus,decimal? amountDue,decimal? totalAmount,string documentUri,DateTimeOffset nextSyncAt,DateTimeOffset completedAt,CancellationToken cancellationToken=default);
    ValueTask MarkStatusSynchronizedAsync(string tenantId,Guid linkRequestId,string workerId,string? externalNumber,string remoteStatus,QuickBooksPaymentStatus paymentStatus,decimal? amountDue,decimal? totalAmount,DateTimeOffset nextSyncAt,CancellationToken cancellationToken=default);
    ValueTask ScheduleStatusSyncRetryAsync(string tenantId,Guid linkRequestId,string workerId,string errorCode,string errorMessage,DateTimeOffset nextSyncAt,CancellationToken cancellationToken=default);
    ValueTask ScheduleRetryAsync(string tenantId,Guid linkRequestId,string workerId,int expectedAttempt,string errorCode,string errorMessage,DateTimeOffset nextAttemptAt,bool terminal,CancellationToken cancellationToken=default);
}
public interface ISageIntacctBillLinkRepository
{
 ValueTask<SageIntacctBillLink>CreateAsync(CreateSageIntacctBillLinkCommand command,CancellationToken cancellationToken=default);ValueTask<IReadOnlyList<SageIntacctBillLink>>ListForDocumentAsync(string tenantId,Guid documentId,CancellationToken cancellationToken=default);ValueTask<SageIntacctBillLink?>ClaimDueAsync(string workerId,TimeSpan leaseDuration,DateTimeOffset now,CancellationToken cancellationToken=default);ValueTask<SageIntacctBillLink?>ClaimStatusSyncDueAsync(string workerId,TimeSpan leaseDuration,DateTimeOffset now,CancellationToken cancellationToken=default);
 ValueTask MarkPublishedAsync(string tenantId,Guid id,string workerId,int expectedAttempt,long externalId,string? number,string remote,QuickBooksPaymentStatus payment,decimal? due,decimal? total,string uri,DateTimeOffset next,DateTimeOffset completed,CancellationToken cancellationToken=default);ValueTask MarkStatusSynchronizedAsync(string tenantId,Guid id,string workerId,string? number,string remote,QuickBooksPaymentStatus payment,decimal? due,decimal? total,DateTimeOffset next,CancellationToken cancellationToken=default);ValueTask ScheduleStatusSyncRetryAsync(string tenantId,Guid id,string workerId,string code,string message,DateTimeOffset next,CancellationToken cancellationToken=default);ValueTask ScheduleRetryAsync(string tenantId,Guid id,string workerId,int expectedAttempt,string code,string message,DateTimeOffset next,bool terminal,CancellationToken cancellationToken=default);
}
public interface ISapDocumentLinkRepository
{
    ValueTask<SapDocumentLink> CreateAsync(CreateSapDocumentLinkCommand command, CancellationToken cancellationToken = default);
    ValueTask<IReadOnlyList<SapDocumentLink>> ListForDocumentAsync(string tenantId, Guid documentId, CancellationToken cancellationToken = default);
    ValueTask<SapDocumentLink?> ClaimDueAsync(string workerId, TimeSpan leaseDuration, DateTimeOffset now, CancellationToken cancellationToken = default);
    ValueTask MarkPublishedAsync(string tenantId, Guid linkRequestId, string workerId, int expectedAttempt,
        string attachmentId, string? externalUri, DateTimeOffset completedAt,
        CancellationToken cancellationToken = default);
    ValueTask ScheduleRetryAsync(string tenantId, Guid linkRequestId, string workerId, int expectedAttempt,
        string errorCode, string errorMessage, DateTimeOffset nextAttemptAt, bool terminal,
        CancellationToken cancellationToken = default);
}

public interface IIntegrationExecutionRepository
{
    ValueTask<IntegrationExecution> StartAsync(
        StartIntegrationExecutionCommand command,
        CancellationToken cancellationToken = default);

    ValueTask<bool> HasSucceededItemAsync(
        string tenantId,
        string providerCode,
        Guid sourceId,
        string sourceFingerprint,
        CancellationToken cancellationToken = default);

    ValueTask RecordItemAsync(
        RecordIntegrationExecutionItemCommand command,
        CancellationToken cancellationToken = default);

    ValueTask<IntegrationExecution> CompleteAsync(
        CompleteIntegrationExecutionCommand command,
        CancellationToken cancellationToken = default);

    ValueTask<IReadOnlyList<IntegrationExecution>> ListAsync(
        string tenantId,
        int limit,
        CancellationToken cancellationToken = default);

    ValueTask<IReadOnlyList<IntegrationExecutionItem>> ListItemsAsync(
        string tenantId,
        Guid executionId,
        int limit,
        CancellationToken cancellationToken = default);

    ValueTask<IntegrationExecutionHealth> GetHealthAsync(
        string tenantId,
        CancellationToken cancellationToken = default);
}
