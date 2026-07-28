namespace Contentverse.Modules.Audit;

public sealed class NullAuditTrail : IAuditTrail
{
    public ValueTask AppendAsync(
        AuditEvent auditEvent,
        CancellationToken cancellationToken = default)
    {
        return ValueTask.CompletedTask;
    }
}
