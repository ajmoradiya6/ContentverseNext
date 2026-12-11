using Contentverse.Infrastructure.PostgreSql;
using Contentverse.Contracts.Services;
using Contentverse.Modules.Licensing;
using Xunit;

namespace Contentverse.Api.Tests;

public sealed class VendorAdministrationPostgreSqlTests
{
    [Fact]
    [Trait("Category", "PostgreSql")]
    public async Task Vendor_read_models_execute_against_the_current_schema()
    {
        var connectionString = Environment.GetEnvironmentVariable("CONTENTVERSE_TEST_POSTGRESQL");
        if (string.IsNullOrWhiteSpace(connectionString)) return;

        await using var dataSource = Npgsql.NpgsqlDataSource.Create(connectionString);
        var repository = new PostgreSqlVendorAdministrationRepository(dataSource);
        var featureUsageRepository = new PostgreSqlVendorFeatureUsageRepository(dataSource);
        var riskRepository = new PostgreSqlVendorCustomerRiskRepository(dataSource);
        var revenueRepository = new PostgreSqlVendorRevenueAnalyticsRepository(dataSource);
        var capacityRepository = new PostgreSqlVendorCapacityForecastRepository(dataSource);
        var now = DateTimeOffset.UtcNow;

        var dashboard = await repository.GetDashboardAsync(now);
        var customers = await repository.SearchCustomersAsync(null, null, null, 1, 25, now);
        var health = await repository.GetPlatformHealthAsync(now);
        var featureUsage = await featureUsageRepository.GetDashboardAsync(now);
        var risks = await riskRepository.SearchAsync(null, null, null, null, null, 1, 25, now);
        var revenue = await revenueRepository.SearchAsync(null, null, null, null, 1, 25, now);
        var capacity = await capacityRepository.SearchAsync(null, null, null, null, null, 1, 25, now);

        Assert.True(dashboard.Totals.TotalCustomers >= 0);
        Assert.True(customers.TotalCount >= customers.Items.Count);
        Assert.True(health.HealthyCustomers + health.AttentionCustomers + health.CriticalCustomers >= 0);
        Assert.True(featureUsage.Totals.TotalFeatures >= featureUsage.Features.Count);
        Assert.True(featureUsage.Totals.EntitledFeatureAssignments >= featureUsage.Totals.ActiveFeatureAssignments30Days);
        Assert.All(featureUsage.Features, feature => Assert.InRange(feature.AdoptionPercent, 0, 100));
        Assert.Equal(risks.Totals.TotalCustomers,
            risks.Totals.HealthyCustomers + risks.Totals.AttentionCustomers + risks.Totals.CriticalCustomers);
        Assert.True(risks.Total >= risks.Items.Count);
        Assert.All(risks.Items, customer =>
        {
            Assert.InRange(customer.RiskScore, 0, 100);
            Assert.Equal(customer.RiskScore, Math.Min(100, customer.Reasons.Sum(reason => reason.Points)));
        });
        Assert.Equal(revenue.Totals.ProjectedMrrMinor * 12, revenue.Totals.ProjectedArrMinor);
        Assert.True(revenue.Total >= revenue.Customers.Count);
        Assert.All(revenue.Currencies, value => Assert.Equal(value.ProjectedMrrMinor * 12, value.ProjectedArrMinor));
        Assert.All(revenue.Customers.Where(value => value.ProjectedMrrMinor.HasValue), value =>
            Assert.True(value.ProjectedMrrMinor >= 0));
        Assert.True(capacity.Total >= capacity.Customers.Count);
        Assert.True(capacity.Totals.ProjectedAssignedSeats30Days >= capacity.Totals.AssignedSeats);
        Assert.True(capacity.Totals.ProjectedAssignedSeats90Days >= capacity.Totals.ProjectedAssignedSeats30Days);
        Assert.True(capacity.Totals.ProjectedDocuments90Days >= capacity.Totals.DocumentCount);
        Assert.True(capacity.Totals.ProjectedStorageBytes90Days >= capacity.Totals.StorageBytes);
        Assert.All(capacity.Customers, value =>
        {
            Assert.InRange(value.OpportunityScore, 0, 100);
            Assert.NotEmpty(value.Reasons);
        });

        if (featureUsage.Features.FirstOrDefault() is { } feature)
        {
            var featureCustomers = await featureUsageRepository.GetFeatureAsync(
                feature.FeatureCode, null, null, 1, 25, now);
            Assert.NotNull(featureCustomers);
            Assert.Equal(feature.FeatureCode, featureCustomers.Feature.FeatureCode);
            Assert.True(featureCustomers.Total >= featureCustomers.Customers.Count);
        }

        if (customers.Items.FirstOrDefault() is { } customer)
        {
            var detail = await repository.FindCustomerAsync(customer.TenantId, now);
            Assert.NotNull(detail);
            Assert.Equal(customer.TenantId, detail.Customer.TenantId);
        }
    }

    [Fact]
    [Trait("Category", "PostgreSql")]
    public async Task Vendor_user_invitation_binds_verified_identity_and_enforces_versioned_updates()
    {
        var connectionString = Environment.GetEnvironmentVariable("CONTENTVERSE_TEST_POSTGRESQL");
        if (string.IsNullOrWhiteSpace(connectionString)) return;

        await using var dataSource = Npgsql.NpgsqlDataSource.Create(connectionString);
        var repository = new PostgreSqlVendorUserRepository(dataSource);
        var suffix = Guid.NewGuid().ToString("N");
        var email = $"vendor-{suffix}@example.test";
        VendorUser? created = null;
        try
        {
            created = await repository.CreateAsync(
                new(email, "Vendor Test User", VendorUserRole.Support),
                "test-administrator",
                DateTimeOffset.UtcNow);
            Assert.Null(created.ProviderSubject);

            var resolved = await repository.ResolveAsync(
                new("keycloak", $"subject-{suffix}", email, true, "Verified Vendor User"),
                DateTimeOffset.UtcNow);
            Assert.NotNull(resolved);
            Assert.Equal($"subject-{suffix}", resolved.ProviderSubject);

            var suspended = await repository.UpdateAsync(
                resolved.VendorUserId,
                new(VendorUserRole.Viewer, VendorUserStatus.Suspended, resolved.Version),
                "test-administrator",
                DateTimeOffset.UtcNow);
            Assert.Equal(VendorUserRole.Viewer, suspended.Role);
            Assert.Equal(VendorUserStatus.Suspended, suspended.Status);
            Assert.Equal(resolved.Version + 1, suspended.Version);
        }
        finally
        {
            if (created is not null)
            {
                await using var cleanup = dataSource.CreateCommand(
                    "DELETE FROM vendor_users WHERE vendor_user_id = @id;");
                cleanup.Parameters.AddWithValue("id", created.VendorUserId);
                await cleanup.ExecuteNonQueryAsync();
            }
        }
    }

    [Fact]
    [Trait("Category", "PostgreSql")]
    public async Task Service_health_records_heartbeats_and_projects_all_operational_queues()
    {
        var connectionString = Environment.GetEnvironmentVariable("CONTENTVERSE_TEST_POSTGRESQL");
        if (string.IsNullOrWhiteSpace(connectionString)) return;

        await using var dataSource = Npgsql.NpgsqlDataSource.Create(connectionString);
        var repository = new PostgreSqlServiceHealthRepository(dataSource);
        var suffix = Guid.NewGuid().ToString("N");
        var serviceKey = $"test-{suffix}";
        var instanceId = $"instance-{suffix}";
        var now = DateTimeOffset.UtcNow;
        try
        {
            await repository.WriteAsync(new ServiceHeartbeat(
                serviceKey, instanceId, "Test Service", "Core", "1.2.3",
                "Test", "test-machine", "Healthy", now.AddMinutes(-1), now));
            var health = await repository.GetAsync(
                [new(serviceKey, "Test Service", "Core")], now, TimeSpan.FromSeconds(45));

            var service = Assert.Single(health.Services);
            Assert.Equal(VendorServiceStatus.Healthy, service.Status);
            Assert.Equal(1, service.ActiveInstances);
            Assert.Equal("1.2.3", Assert.Single(service.Versions));
            Assert.Equal(5, health.Queues.Count);
            Assert.True(health.DatabaseResponseMilliseconds >= 0);
        }
        finally
        {
            await using var cleanup = dataSource.CreateCommand(
                "DELETE FROM service_instance_heartbeats WHERE service_key = @service_key AND instance_id = @instance_id;");
            cleanup.Parameters.AddWithValue("service_key", serviceKey);
            cleanup.Parameters.AddWithValue("instance_id", instanceId);
            await cleanup.ExecuteNonQueryAsync();
        }
    }

    [Fact]
    [Trait("Category", "PostgreSql")]
    public async Task Vendor_incidents_deduplicate_and_resolve_only_after_stable_recovery()
    {
        var connectionString = Environment.GetEnvironmentVariable("CONTENTVERSE_TEST_POSTGRESQL");
        if (string.IsNullOrWhiteSpace(connectionString)) return;

        await using var dataSource = Npgsql.NpgsqlDataSource.Create(connectionString);
        var repository = new PostgreSqlVendorIncidentRepository(dataSource);
        var key = $"test-queue-{Guid.NewGuid():N}";
        var now = DateTimeOffset.UtcNow;
        try
        {
            var unhealthy = IncidentSnapshot(key, VendorServiceStatus.Degraded, now);
            var opened = await repository.EvaluateAsync(unhealthy, now, TimeSpan.FromMinutes(1));
            Assert.Equal(VendorIncidentNotificationKind.Opened, Assert.Single(opened).Kind);

            var duplicate = await repository.EvaluateAsync(unhealthy, now.AddSeconds(30), TimeSpan.FromMinutes(1));
            Assert.Empty(duplicate);
            var page = await repository.SearchAsync(key, VendorIncidentStatus.Open, null, 1, 25, now.AddSeconds(30));
            var incident = Assert.Single(page.Items);
            Assert.Equal(VendorIncidentSeverity.Warning, incident.Severity);

            var healthy = IncidentSnapshot(key, VendorServiceStatus.Healthy, now.AddMinutes(1));
            Assert.Empty(await repository.EvaluateAsync(healthy, now.AddMinutes(1), TimeSpan.FromMinutes(1)));
            var resolved = await repository.EvaluateAsync(healthy, now.AddMinutes(2).AddSeconds(1), TimeSpan.FromMinutes(1));
            Assert.Equal(VendorIncidentNotificationKind.Resolved, Assert.Single(resolved).Kind);
            var detail = await repository.FindAsync(incident.IncidentId);
            Assert.NotNull(detail);
            Assert.Equal(VendorIncidentStatus.Resolved, detail.Incident.Status);
            Assert.Contains(detail.Timeline, value => value.Kind == VendorIncidentEventKind.RecoveryObserved);
            Assert.Contains(detail.Timeline, value => value.Kind == VendorIncidentEventKind.AutoResolved);
        }
        finally
        {
            await using var cleanup = dataSource.CreateCommand("""
                DELETE FROM vendor_incidents WHERE fingerprint = @fingerprint;
                DELETE FROM vendor_health_observations WHERE source_type = 'Queue' AND source_key = @key;
                """);
            cleanup.Parameters.AddWithValue("fingerprint", $"Queue:{key}");
            cleanup.Parameters.AddWithValue("key", key);
            await cleanup.ExecuteNonQueryAsync();
        }
    }

    [Fact]
    [Trait("Category", "PostgreSql")]
    public async Task Vendor_alert_rules_deduplicate_recover_and_record_delivery()
    {
        var connectionString = Environment.GetEnvironmentVariable("CONTENTVERSE_TEST_POSTGRESQL");
        if (string.IsNullOrWhiteSpace(connectionString)) return;

        await using var dataSource = Npgsql.NpgsqlDataSource.Create(connectionString);
        var repository = new PostgreSqlVendorAlertRepository(dataSource);
        var now = DateTimeOffset.UtcNow;
        VendorAlertRule? rule = null;
        try
        {
            rule = await repository.SaveRuleAsync(null, new(
                $"Risk test {Guid.NewGuid():N}", VendorAlertConditionType.CustomerRiskScore, 50,
                VendorAlertScopeType.Estate, null, VendorAlertChannel.InApp,
                VendorAlertFrequency.Immediate, 60, true, null), "test", now);
            var signal = new VendorAlertSignal("customer:test", "test", "test-plan", "High risk", "Risk score is high.", "Warning");

            var opened = Assert.Single(await repository.ApplyEvaluationAsync(rule, [signal], now));
            Assert.True(opened.Notify);
            Assert.Equal(VendorAlertStatus.Active, opened.Alert.Status);

            var duplicate = Assert.Single(await repository.ApplyEvaluationAsync(rule, [signal], now.AddMinutes(1)));
            Assert.False(duplicate.Notify);

            var recovered = Assert.Single(await repository.ApplyEvaluationAsync(rule, [], now.AddMinutes(2)));
            Assert.True(recovered.Notify);
            Assert.Equal(VendorAlertStatus.Recovered, recovered.Alert.Status);
            await repository.RecordDeliveryAsync(recovered.Alert.AlertId, rule.RuleId, VendorAlertChannel.InApp,
                VendorAlertDeliveryStatus.Delivered, null, null, now.AddMinutes(2));

            var dashboard = await repository.GetDashboardAsync(now.AddMinutes(2));
            Assert.Contains(dashboard.Rules, value => value.RuleId == rule.RuleId);
            Assert.Contains(dashboard.Alerts, value => value.AlertId == recovered.Alert.AlertId && value.Status == VendorAlertStatus.Recovered);
            Assert.Contains(dashboard.Deliveries, value => value.AlertId == recovered.Alert.AlertId && value.Status == VendorAlertDeliveryStatus.Delivered);
        }
        finally
        {
            if (rule is not null)
            {
                await using var cleanup = dataSource.CreateCommand("DELETE FROM vendor_alert_rules WHERE rule_id=@id");
                cleanup.Parameters.AddWithValue("id", rule.RuleId);
                await cleanup.ExecuteNonQueryAsync();
            }
        }
    }

    [Fact]
    [Trait("Category", "PostgreSql")]
    public async Task Active_maintenance_suppresses_new_matching_incidents()
    {
        var connectionString = Environment.GetEnvironmentVariable("CONTENTVERSE_TEST_POSTGRESQL");
        if (string.IsNullOrWhiteSpace(connectionString)) return;

        await using var dataSource = Npgsql.NpgsqlDataSource.Create(connectionString);
        var repository = new PostgreSqlVendorIncidentRepository(dataSource);
        var key = $"test-service-{Guid.NewGuid():N}";
        var now = DateTimeOffset.UtcNow;
        VendorMaintenanceWindow? maintenance = null;
        try
        {
            maintenance = await repository.CreateMaintenanceAsync(new("Test maintenance", "Integration-test suppression",
                VendorIncidentSourceType.Service, key, now.AddMinutes(-1), now.AddMinutes(10)), "test", now);
            var notifications = await repository.EvaluateAsync(new(VendorServiceStatus.Degraded, 0, 0, 1, 0,
                [new(key, "Test Service", "Core", VendorServiceStatus.Down, 0, 1, ["test"], now, null, "Unavailable")],
                [], [], now), now, TimeSpan.FromMinutes(1));
            Assert.Empty(notifications);
            var page = await repository.SearchAsync(key, VendorIncidentStatus.Open, null, 1, 25, now);
            Assert.Empty(page.Items);
        }
        finally
        {
            await using var cleanup = dataSource.CreateCommand("""
                DELETE FROM vendor_incidents WHERE fingerprint = @fingerprint;
                DELETE FROM vendor_health_observations WHERE source_type = 'Service' AND source_key = @key;
                DELETE FROM vendor_maintenance_windows WHERE maintenance_window_id = @maintenance_id;
                """);
            cleanup.Parameters.AddWithValue("fingerprint", $"Service:{key}");
            cleanup.Parameters.AddWithValue("key", key);
            cleanup.Parameters.AddWithValue("maintenance_id", maintenance?.MaintenanceWindowId ?? Guid.Empty);
            await cleanup.ExecuteNonQueryAsync();
        }
    }

    private static VendorServiceHealthSnapshot IncidentSnapshot(string queueKey, VendorServiceStatus status, DateTimeOffset at) =>
        new(status, 0, 0, 0, 0, [],
            [new(queueKey, "Test Queue", status, status == VendorServiceStatus.Healthy ? 0 : 5, 0, 0, status == VendorServiceStatus.Healthy ? null : at.AddMinutes(-15))],
            [], at);
}
