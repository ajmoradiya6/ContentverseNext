using Contentverse.Modules.Audit;
using Contentverse.Modules.Capture;
using Contentverse.Modules.Notifications;
using Contentverse.Worker.BatchScanning;
using Microsoft.Extensions.Logging.Abstractions;

namespace Contentverse.Modules.Capture.Tests;

public sealed class CaptureHealthAlertTests
{
    [Theory]
    [InlineData(CaptureHealthAlertKind.Activated, "require attention", AuditAction.CaptureHealthAlertRaised)]
    [InlineData(CaptureHealthAlertKind.Resolved, "recovered", AuditAction.CaptureHealthAlertResolved)]
    public async Task Health_alerts_are_deduplicated_in_email_queue_and_audited(
        CaptureHealthAlertKind kind, string subjectFragment, string auditAction)
    {
        var alert = new CaptureHealthAlertEvent("tenant", kind, 3, kind == CaptureHealthAlertKind.Resolved ? 0 : 1,
            0, 0, 0, DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow, ["admin@example.test"]);
        var repository = new AlertRepositoryStub([alert]);
        var email = new EmailQueueStub();
        var audit = new AuditTrailStub();
        var processor = new CaptureHealthAlertProcessor(repository, email, audit,
            NullLogger<CaptureHealthAlertProcessor>.Instance);

        await processor.EvaluateAsync(new CaptureHealthAlertOptions { MaxEmailAttempts = 4 });

        var queued = Assert.Single(email.Commands);
        Assert.Contains(subjectFragment, queued.Subject, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("capture-health:tenant:3:" + kind.ToString().ToLowerInvariant(), queued.IdempotencyKey);
        Assert.Equal(4, queued.MaxAttempts);
        Assert.Contains("No document names", queued.Body, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(auditAction, Assert.Single(audit.Events).Action);
    }

    [Fact]
    public async Task Health_alert_without_saas_admin_recipient_remains_audited_without_queue_failure()
    {
        var alert = new CaptureHealthAlertEvent("on-prem", CaptureHealthAlertKind.Activated, 1,
            0, 1, 0, 0, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, []);
        var email = new EmailQueueStub();
        var audit = new AuditTrailStub();
        var processor = new CaptureHealthAlertProcessor(new AlertRepositoryStub([alert]), email, audit,
            NullLogger<CaptureHealthAlertProcessor>.Instance);

        await processor.EvaluateAsync(new CaptureHealthAlertOptions());

        Assert.Empty(email.Commands);
        Assert.Equal(AuditAction.CaptureHealthAlertRaised, Assert.Single(audit.Events).Action);
    }

    private sealed class AlertRepositoryStub(IReadOnlyList<CaptureHealthAlertEvent> alerts)
        : ICaptureHealthAlertRepository
    {
        public ValueTask<IReadOnlyList<CaptureHealthAlertEvent>> EvaluateAsync(
            DateTimeOffset evaluatedAt, TimeSpan reminderInterval, int limit,
            CancellationToken cancellationToken = default) => ValueTask.FromResult(alerts);
    }

    private sealed class EmailQueueStub : IEmailNotificationQueue
    {
        public List<QueueEmailNotificationCommand> Commands { get; } = [];
        public ValueTask<EmailNotificationReceipt> EnqueueAsync(
            QueueEmailNotificationCommand command, CancellationToken cancellationToken = default)
        {
            Commands.Add(command);
            return ValueTask.FromResult(new EmailNotificationReceipt(command.NotificationId, command.TenantId,
                EmailNotificationStatus.Queued, 0, command.MaxAttempts, null, command.CreatedAt, null));
        }
        public ValueTask<EmailNotificationJob?> DequeueAsync(string workerId, TimeSpan leaseDuration,
            CancellationToken cancellationToken = default) => ValueTask.FromResult<EmailNotificationJob?>(null);
        public ValueTask MarkSucceededAsync(string tenantId, Guid notificationId, string workerId,
            int expectedAttempt,
            CancellationToken cancellationToken = default) => ValueTask.CompletedTask;
        public ValueTask<EmailNotificationReceipt> MarkFailedAsync(string tenantId, Guid notificationId,
            string workerId, int expectedAttempt, EmailDeliveryResult result, TimeSpan retryDelay,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public ValueTask<EmailNotificationReceipt?> FindAsync(string tenantId, Guid notificationId,
            CancellationToken cancellationToken = default) => ValueTask.FromResult<EmailNotificationReceipt?>(null);
        public ValueTask<NotificationDeliveryHealth> GetHealthAsync(string tenantId,
            CancellationToken cancellationToken = default) => ValueTask.FromResult(
                new NotificationDeliveryHealth(0, 0, 0, 0, 0, 0, 0, 0, null, null, null, null));
    }

    private sealed class AuditTrailStub : IAuditTrail
    {
        public List<AuditEvent> Events { get; } = [];
        public ValueTask AppendAsync(AuditEvent auditEvent, CancellationToken cancellationToken = default)
        {
            Events.Add(auditEvent);
            return ValueTask.CompletedTask;
        }
    }
}
