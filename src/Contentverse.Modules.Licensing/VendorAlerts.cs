namespace Contentverse.Modules.Licensing;

public enum VendorAlertConditionType { CustomerRiskScore, InactivityDays, AdoptionBelowPercent, UsageDeclinePercent, SubscriptionPastDue, CancellationScheduled, TrialExpiringDays, SeatUtilizationPercent, SeatCapacityDays, StorageGrowthBytes, OpenIncident }
public enum VendorAlertScopeType { Estate, Plan, Customer }
public enum VendorAlertChannel { InApp, Email, InAppAndEmail }
public enum VendorAlertFrequency { Immediate, Daily, Weekly }
public enum VendorAlertStatus { Active, Recovered }
public enum VendorAlertDeliveryStatus { Delivered, Queued, Processing, RetryScheduled, Succeeded, Failed, Skipped }

public sealed record VendorAlertRule(Guid RuleId, string Name, VendorAlertConditionType ConditionType,
    decimal? Threshold, VendorAlertScopeType ScopeType, string? ScopeValue, VendorAlertChannel Channel,
    VendorAlertFrequency Frequency, int CooldownMinutes, bool Enabled, int Version,
    string CreatedBy, string UpdatedBy, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt);
public sealed record SaveVendorAlertRule(string Name, VendorAlertConditionType ConditionType, decimal? Threshold,
    VendorAlertScopeType ScopeType, string? ScopeValue, VendorAlertChannel Channel,
    VendorAlertFrequency Frequency, int CooldownMinutes, bool Enabled, int? Version);
public sealed record VendorAlertSignal(string Fingerprint, string? TenantId, string? PlanCode, string Title, string Detail, string Severity);
public sealed record VendorActiveAlert(Guid AlertId, Guid RuleId, string RuleName, string Fingerprint,
    string? TenantId, string Title, string Detail, string Severity, VendorAlertStatus Status,
    DateTimeOffset TriggeredAt, DateTimeOffset LastObservedAt, DateTimeOffset? RecoveredAt);
public sealed record VendorAlertDelivery(Guid DeliveryId, Guid AlertId, string RuleName, VendorAlertChannel Channel,
    VendorAlertDeliveryStatus Status, Guid? NotificationId, string? ErrorCode, DateTimeOffset CreatedAt, DateTimeOffset? CompletedAt);
public sealed record VendorAlertEvaluation(VendorActiveAlert Alert, bool Notify, VendorAlertChannel Channel, int Generation);
public sealed record VendorAlertDashboard(IReadOnlyList<VendorAlertRule> Rules, IReadOnlyList<VendorActiveAlert> Alerts,
    IReadOnlyList<VendorAlertDelivery> Deliveries, int ActiveCount, int FailedDeliveryCount, DateTimeOffset GeneratedAt);

public interface IVendorAlertRepository
{
    ValueTask<VendorAlertDashboard> GetDashboardAsync(DateTimeOffset at, CancellationToken cancellationToken = default);
    ValueTask<VendorAlertRule> SaveRuleAsync(Guid? ruleId, SaveVendorAlertRule request, string actor, DateTimeOffset at, CancellationToken cancellationToken = default);
    ValueTask<IReadOnlyList<VendorAlertRule>> ListEnabledRulesAsync(CancellationToken cancellationToken = default);
    ValueTask<IReadOnlyList<VendorAlertEvaluation>> ApplyEvaluationAsync(VendorAlertRule rule, IReadOnlyList<VendorAlertSignal> signals, DateTimeOffset at, CancellationToken cancellationToken = default);
    ValueTask RecordDeliveryAsync(Guid alertId, Guid ruleId, VendorAlertChannel channel, VendorAlertDeliveryStatus status,
        Guid? notificationId, string? errorCode, DateTimeOffset at, CancellationToken cancellationToken = default);
}
