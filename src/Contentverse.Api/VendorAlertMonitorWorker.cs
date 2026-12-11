using Contentverse.Modules.Licensing;
using Contentverse.Modules.Notifications;
using Microsoft.Extensions.Options;

namespace Contentverse.Api;

public sealed class VendorAlertMonitorWorker(
    IServiceScopeFactory scopes,
    IOptions<VendorIncidentMonitorOptions> options,
    ILogger<VendorAlertMonitorWorker> logger) : BackgroundService
{
    private const int PageSize = 100;

    protected override async Task ExecuteAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await EvaluateAsync(scope.ServiceProvider, token);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
            catch (Exception ex) { logger.LogError("Vendor alert evaluation failed with {ErrorType}; evaluation will retry.", ex.GetType().Name); }

            await Task.Delay(TimeSpan.FromSeconds(60), token);
        }
    }

    private async Task EvaluateAsync(IServiceProvider services, CancellationToken token)
    {
        var at = DateTimeOffset.UtcNow;
        var repository = services.GetRequiredService<IVendorAlertRepository>();
        foreach (var rule in await repository.ListEnabledRulesAsync(token))
        {
            var signals = await SignalsAsync(services, rule, at, token);
            foreach (var evaluation in await repository.ApplyEvaluationAsync(rule, signals, at, token))
            {
                if (!evaluation.Notify) continue;
                if (evaluation.Channel is VendorAlertChannel.InApp or VendorAlertChannel.InAppAndEmail)
                    await repository.RecordDeliveryAsync(evaluation.Alert.AlertId, rule.RuleId, VendorAlertChannel.InApp, VendorAlertDeliveryStatus.Delivered, null, null, at, token);
                if (evaluation.Channel is VendorAlertChannel.Email or VendorAlertChannel.InAppAndEmail)
                    await QueueEmailAsync(services, repository, rule, evaluation, at, token);
            }
        }
    }

    private async Task QueueEmailAsync(IServiceProvider services, IVendorAlertRepository repository, VendorAlertRule rule, VendorAlertEvaluation evaluation, DateTimeOffset at, CancellationToken token)
    {
        var tenant = options.Value.NotificationTenantId;
        if (string.IsNullOrWhiteSpace(tenant))
        {
            await repository.RecordDeliveryAsync(evaluation.Alert.AlertId, rule.RuleId, VendorAlertChannel.Email, VendorAlertDeliveryStatus.Skipped, null, "NotificationTenantNotConfigured", at, token);
            return;
        }

        var recipients = (await services.GetRequiredService<IVendorUserRepository>().ListAsync(token))
            .Where(x => x.Status == VendorUserStatus.Active && x.Role is VendorUserRole.Administrator or VendorUserRole.Support)
            .Select(x => x.Email).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (recipients.Length == 0)
        {
            await repository.RecordDeliveryAsync(evaluation.Alert.AlertId, rule.RuleId, VendorAlertChannel.Email, VendorAlertDeliveryStatus.Skipped, null, "NoRecipients", at, token);
            return;
        }

        var notificationId = Guid.NewGuid();
        await services.GetRequiredService<IEmailNotificationQueue>().EnqueueAsync(new(
            notificationId, tenant, null, "system:vendor-alerts",
            $"vendor-alert:{evaluation.Alert.AlertId}:{evaluation.Generation}",
            $"vendor-alert:{evaluation.Alert.AlertId}", recipients, [], [],
            $"[Contentverse] {evaluation.Alert.Title}",
            $"{evaluation.Alert.Detail}\n\nRule: {rule.Name}\nSeverity: {evaluation.Alert.Severity}\nOpen Vendor Alerts: /vendor/alerts\n\nThis message contains aggregate monitoring information only.",
            EmailBodyFormat.PlainText, 5, at), token);
        await repository.RecordDeliveryAsync(evaluation.Alert.AlertId, rule.RuleId, VendorAlertChannel.Email, VendorAlertDeliveryStatus.Queued, notificationId, null, at, token);
    }

    private static async Task<IReadOnlyList<VendorAlertSignal>> SignalsAsync(IServiceProvider services, VendorAlertRule rule, DateTimeOffset at, CancellationToken token)
    {
        var signals = new List<VendorAlertSignal>();
        bool InScope(string tenant, string? plan) => rule.ScopeType == VendorAlertScopeType.Estate
            || (rule.ScopeType == VendorAlertScopeType.Customer && tenant == rule.ScopeValue)
            || (rule.ScopeType == VendorAlertScopeType.Plan && plan == rule.ScopeValue);
        var threshold = rule.Threshold ?? (rule.ConditionType switch
        {
            VendorAlertConditionType.CustomerRiskScore => 50,
            VendorAlertConditionType.InactivityDays => 30,
            VendorAlertConditionType.AdoptionBelowPercent => 25,
            VendorAlertConditionType.UsageDeclinePercent => 25,
            VendorAlertConditionType.TrialExpiringDays => 7,
            VendorAlertConditionType.SeatUtilizationPercent => 90,
            VendorAlertConditionType.SeatCapacityDays => 30,
            VendorAlertConditionType.StorageGrowthBytes => 1073741824,
            _ => 0
        });

        if (rule.ConditionType is VendorAlertConditionType.CustomerRiskScore or VendorAlertConditionType.InactivityDays or VendorAlertConditionType.AdoptionBelowPercent or VendorAlertConditionType.UsageDeclinePercent)
        {
            var repository = services.GetRequiredService<IVendorCustomerRiskRepository>();
            for (var pageNumber = 1; ; pageNumber++)
            {
                var page = await repository.SearchAsync(null, null, null, null, null, pageNumber, PageSize, at, token);
                foreach (var x in page.Items.Where(x => InScope(x.TenantId, x.PlanCode)))
                {
                    var days = (decimal)(at - x.LastActivityAt).TotalDays;
                    var hit = rule.ConditionType switch
                    {
                        VendorAlertConditionType.CustomerRiskScore => x.RiskScore >= threshold,
                        VendorAlertConditionType.InactivityDays => days >= threshold,
                        VendorAlertConditionType.AdoptionBelowPercent => x.EntitledFeatures > 0 && x.AdoptionPercent < threshold,
                        VendorAlertConditionType.UsageDeclinePercent => x.ActivityTrendPercent <= -threshold,
                        _ => false
                    };
                    if (hit) signals.Add(new($"customer:{x.TenantId}", x.TenantId, x.PlanCode, $"{rule.Name}: {x.DisplayName}", rule.ConditionType switch
                    {
                        VendorAlertConditionType.CustomerRiskScore => $"Customer risk score is {x.RiskScore}/100.",
                        VendorAlertConditionType.InactivityDays => $"No recorded activity for {Math.Floor(days)} days.",
                        VendorAlertConditionType.AdoptionBelowPercent => $"Feature adoption is {x.AdoptionPercent}%.",
                        _ => $"Feature activity declined {Math.Abs(x.ActivityTrendPercent)}%."
                    }, x.RiskLevel == VendorCustomerRiskLevel.Critical ? "Critical" : "Warning"));
                }
                if (pageNumber * PageSize >= page.Total) break;
            }
        }
        else if (rule.ConditionType is VendorAlertConditionType.SubscriptionPastDue or VendorAlertConditionType.CancellationScheduled or VendorAlertConditionType.TrialExpiringDays)
        {
            var repository = services.GetRequiredService<IVendorRevenueAnalyticsRepository>();
            for (var pageNumber = 1; ; pageNumber++)
            {
                var page = await repository.SearchAsync(null, null, null, null, pageNumber, PageSize, at, token);
                foreach (var x in page.Customers.Where(x => InScope(x.TenantId, x.PlanCode)))
                {
                    var hit = rule.ConditionType switch
                    {
                        VendorAlertConditionType.SubscriptionPastDue => x.State == VendorRevenueCustomerState.PastDue,
                        VendorAlertConditionType.CancellationScheduled => x.CancelAtPeriodEnd,
                        VendorAlertConditionType.TrialExpiringDays => x.State == VendorRevenueCustomerState.Trialing && x.CurrentPeriodEndsAt is { } end && end <= at.AddDays((double)threshold),
                        _ => false
                    };
                    if (hit) signals.Add(new($"customer:{x.TenantId}", x.TenantId, x.PlanCode, $"{rule.Name}: {x.DisplayName}", $"Subscription condition: {x.State}.", x.State == VendorRevenueCustomerState.PastDue ? "Critical" : "Warning"));
                }
                if (pageNumber * PageSize >= page.Total) break;
            }
        }
        else if (rule.ConditionType is VendorAlertConditionType.SeatUtilizationPercent or VendorAlertConditionType.SeatCapacityDays or VendorAlertConditionType.StorageGrowthBytes)
        {
            var repository = services.GetRequiredService<IVendorCapacityForecastRepository>();
            for (var pageNumber = 1; ; pageNumber++)
            {
                var page = await repository.SearchAsync(null, null, null, null, null, pageNumber, PageSize, at, token);
                foreach (var x in page.Customers.Where(x => InScope(x.TenantId, x.PlanCode)))
                {
                    var hit = rule.ConditionType switch
                    {
                        VendorAlertConditionType.SeatUtilizationPercent => x.SeatUtilizationPercent >= threshold,
                        VendorAlertConditionType.SeatCapacityDays => x.EstimatedSeatCapacityDays is { } days && days <= threshold,
                        VendorAlertConditionType.StorageGrowthBytes => x.StorageAdded30Days >= threshold,
                        _ => false
                    };
                    if (hit) signals.Add(new($"customer:{x.TenantId}", x.TenantId, x.PlanCode, $"{rule.Name}: {x.DisplayName}", rule.ConditionType == VendorAlertConditionType.SeatUtilizationPercent
                        ? $"Seat utilization is {x.SeatUtilizationPercent}%."
                        : rule.ConditionType == VendorAlertConditionType.SeatCapacityDays
                            ? $"Seat capacity may be reached in approximately {x.EstimatedSeatCapacityDays} days."
                            : $"Storage grew by {x.StorageAdded30Days} bytes in 30 days.", x.Urgency == VendorCapacityUrgency.Immediate ? "Critical" : "Warning"));
                }
                if (pageNumber * PageSize >= page.Total) break;
            }
        }
        else if (rule.ConditionType == VendorAlertConditionType.OpenIncident)
        {
            var repository = services.GetRequiredService<IVendorIncidentRepository>();
            for (var pageNumber = 1; ; pageNumber++)
            {
                var page = await repository.SearchAsync(null, VendorIncidentStatus.Open, null, pageNumber, PageSize, at, token);
                foreach (var x in page.Items) signals.Add(new($"incident:{x.IncidentId}", null, null, $"{rule.Name}: {x.Title}", x.Detail, x.Severity.ToString()));
                if (pageNumber * PageSize >= page.Total) break;
            }
        }
        return signals;
    }
}
