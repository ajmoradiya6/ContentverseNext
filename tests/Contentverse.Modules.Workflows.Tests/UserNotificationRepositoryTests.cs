using Contentverse.Infrastructure.PostgreSql;
using Contentverse.Contracts.Jobs;
using Contentverse.Modules.Notifications;
using Npgsql;

namespace Contentverse.Modules.Workflows.Tests;

public sealed class UserNotificationRepositoryTests
{
    [Fact]
    public async Task Inbox_is_tenant_scoped_cursor_paged_and_supports_read_and_dismiss()
    {
        var connectionString = ConnectionString();
        if (connectionString is null) return;
        await using var dataSource = NpgsqlDataSource.Create(connectionString);
        var firstTenant = $"notification-a-{Guid.NewGuid():N}";
        var secondTenant = $"notification-b-{Guid.NewGuid():N}";
        const string recipient = "akshay";
        try
        {
            await CreateTenantAsync(dataSource, firstTenant);
            await CreateTenantAsync(dataSource, secondTenant);
            var newest = await SeedAsync(dataSource, firstTenant, recipient, "Newest", DateTimeOffset.UtcNow);
            var middle = await SeedAsync(dataSource, firstTenant, recipient, "Middle", DateTimeOffset.UtcNow.AddMinutes(-1));
            await SeedAsync(dataSource, firstTenant, recipient, "Oldest", DateTimeOffset.UtcNow.AddMinutes(-2));
            var otherTenant = await SeedAsync(dataSource, secondTenant, recipient, "Other tenant", DateTimeOffset.UtcNow.AddMinutes(1));

            var repository = new PostgreSqlUserNotificationRepository(dataSource);
            var firstPage = await repository.ListAsync(firstTenant, recipient, 2, null);
            Assert.Equal(["Newest", "Middle"], firstPage.Items.Select(value => value.Title));
            Assert.Equal(3, firstPage.UnreadCount);
            Assert.NotNull(firstPage.NextCursor);

            var secondPage = await repository.ListAsync(firstTenant, recipient, 2, firstPage.NextCursor);
            Assert.Equal("Oldest", Assert.Single(secondPage.Items).Title);
            Assert.Null(secondPage.NextCursor);
            Assert.False(await repository.MarkReadAsync(firstTenant, recipient, otherTenant));
            Assert.True(await repository.MarkReadAsync(firstTenant, recipient, newest));
            Assert.Equal(2, await repository.GetUnreadCountAsync(firstTenant, recipient));
            Assert.Equal(1, await repository.DismissReadAsync(firstTenant, recipient));
            Assert.True(await repository.DismissAsync(firstTenant, recipient, middle));

            var remaining = await repository.ListAsync(firstTenant, recipient, 100, null);
            Assert.Single(remaining.Items);
            Assert.Equal("Oldest", remaining.Items[0].Title);
            Assert.Equal(1, remaining.UnreadCount);
        }
        finally
        {
            await DeleteTenantAsync(dataSource, firstTenant);
            await DeleteTenantAsync(dataSource, secondTenant);
        }
    }

    [Fact]
    public async Task Inbox_filters_unread_and_action_required_with_complete_counts()
    {
        var connectionString = ConnectionString();
        if (connectionString is null) return;
        await using var dataSource = NpgsqlDataSource.Create(connectionString);
        var tenant = $"notification-filters-{Guid.NewGuid():N}";
        const string recipient = "akshay";
        try
        {
            await CreateTenantAsync(dataSource, tenant);
            var action = await SeedAsync(dataSource, tenant, recipient, "Approval needed", DateTimeOffset.UtcNow);
            var unread = await SeedAsync(dataSource, tenant, recipient, "Unread update", DateTimeOffset.UtcNow.AddMinutes(-1));
            var read = await SeedAsync(dataSource, tenant, recipient, "Read update", DateTimeOffset.UtcNow.AddMinutes(-2));
            await using (var update = dataSource.CreateCommand("""
                UPDATE user_notifications
                SET requires_action = notification_id = @action,
                    read_at = CASE WHEN notification_id = @read THEN now() ELSE NULL END
                WHERE notification_id IN (@action, @unread, @read)
                """))
            {
                update.Parameters.AddWithValue("action", action);
                update.Parameters.AddWithValue("unread", unread);
                update.Parameters.AddWithValue("read", read);
                await update.ExecuteNonQueryAsync();
            }

            var repository = new PostgreSqlUserNotificationRepository(dataSource);
            var unreadView = await repository.ListAsync(
                tenant, recipient, 20, null, UserNotificationView.Unread);
            Assert.Equal(["Approval needed", "Unread update"], unreadView.Items.Select(value => value.Title));
            Assert.Equal(3, unreadView.TotalCount);
            Assert.Equal(2, unreadView.UnreadCount);
            Assert.Equal(1, unreadView.ActionRequiredCount);

            var actionView = await repository.ListAsync(
                tenant, recipient, 20, null, UserNotificationView.ActionRequired);
            Assert.Equal("Approval needed", Assert.Single(actionView.Items).Title);
            Assert.Equal(3, actionView.TotalCount);
            Assert.Equal(2, actionView.UnreadCount);
            Assert.Equal(1, actionView.ActionRequiredCount);
        }
        finally
        {
            await DeleteTenantAsync(dataSource, tenant);
        }
    }

    [Fact]
    public async Task Resolving_an_entity_closes_all_action_notifications_without_crossing_tenants()
    {
        var connectionString = ConnectionString();
        if (connectionString is null) return;
        await using var dataSource = NpgsqlDataSource.Create(connectionString);
        var firstTenant = $"notification-resolve-a-{Guid.NewGuid():N}";
        var secondTenant = $"notification-resolve-b-{Guid.NewGuid():N}";
        var entityId = Guid.NewGuid().ToString();
        const string recipient = "akshay";
        try
        {
            await CreateTenantAsync(dataSource, firstTenant);
            await CreateTenantAsync(dataSource, secondTenant);
            var first = await SeedAsync(dataSource, firstTenant, recipient, "Approval assigned", DateTimeOffset.UtcNow);
            var second = await SeedAsync(dataSource, firstTenant, "reviewer", "Approval delegated", DateTimeOffset.UtcNow);
            var otherTenant = await SeedAsync(dataSource, secondTenant, recipient, "Other tenant approval", DateTimeOffset.UtcNow);
            await using (var update = dataSource.CreateCommand("""
                UPDATE notification_events event
                SET entity_type = 'RepositoryAccessRequest', entity_id = @entity
                FROM user_notifications notification
                WHERE notification.event_id = event.event_id
                  AND notification.notification_id IN (@first, @second, @other);
                UPDATE user_notifications
                SET requires_action = true
                WHERE notification_id IN (@first, @second, @other)
                """))
            {
                update.Parameters.AddWithValue("entity", entityId);
                update.Parameters.AddWithValue("first", first);
                update.Parameters.AddWithValue("second", second);
                update.Parameters.AddWithValue("other", otherTenant);
                await update.ExecuteNonQueryAsync();
            }

            var repository = new PostgreSqlUserNotificationRepository(dataSource);
            Assert.Equal(2, await repository.ResolveEntityAsync(
                firstTenant, "RepositoryAccessRequest", entityId));

            var firstTenantActions = await repository.ListAsync(
                firstTenant, recipient, 20, null, UserNotificationView.ActionRequired);
            Assert.Empty(firstTenantActions.Items);
            Assert.Equal(0, firstTenantActions.ActionRequiredCount);
            Assert.Equal(0, firstTenantActions.UnreadCount);

            var otherTenantActions = await repository.ListAsync(
                secondTenant, recipient, 20, null, UserNotificationView.ActionRequired);
            Assert.Equal("Other tenant approval", Assert.Single(otherTenantActions.Items).Title);
            Assert.Equal(1, otherTenantActions.ActionRequiredCount);
        }
        finally
        {
            await DeleteTenantAsync(dataSource, firstTenant);
            await DeleteTenantAsync(dataSource, secondTenant);
        }
    }

    [Fact]
    public async Task Canonical_recipient_unifies_subject_guid_and_email_without_crossing_tenants()
    {
        var connectionString = ConnectionString();
        if (connectionString is null) return;
        await using var dataSource = NpgsqlDataSource.Create(connectionString);
        var firstTenant = $"notification-identity-a-{Guid.NewGuid():N}";
        var secondTenant = $"notification-identity-b-{Guid.NewGuid():N}";
        var firstUser = Guid.NewGuid();
        var secondUser = Guid.NewGuid();
        const string subject = "shared-keycloak-subject";
        try
        {
            await CreateIdentityFixtureAsync(dataSource, firstTenant, firstUser, subject, "akshay-a@example.test");
            await CreateIdentityFixtureAsync(dataSource, secondTenant, secondUser, subject, "akshay-b@example.test");
            var publisher = new PostgreSqlUserNotificationPublisher(dataSource);
            var firstCommand = new PublishUserNotificationCommand(
                firstTenant, firstUser.ToString(), null, "IdentityTest", "User", firstUser.ToString(),
                UserNotificationSeverity.Attention, "Canonical notification", "Identity normalized",
                "/notifications", false, $"identity:{firstUser}");
            await publisher.PublishAsync(firstCommand);
            await publisher.PublishAsync(firstCommand with { RecipientUserId = subject });
            await publisher.PublishAsync(new(
                secondTenant, secondUser.ToString(), null, "IdentityTest", "User", secondUser.ToString(),
                UserNotificationSeverity.Info, "Other tenant notification", "Tenant isolated",
                "/notifications", false, $"identity:{secondUser}"));

            var repository = new PostgreSqlUserNotificationRepository(dataSource);
            var bySubject = await repository.ListAsync(firstTenant, subject, 20, null);
            Assert.Equal("Canonical notification", Assert.Single(bySubject.Items).Title);
            var byEmail = await repository.ListAsync(firstTenant, "akshay-a@example.test", 20, null);
            Assert.Single(byEmail.Items);
            Assert.DoesNotContain(bySubject.Items, value => value.Title == "Other tenant notification");
            Assert.True(await repository.MarkReadAsync(
                firstTenant, subject, bySubject.Items[0].NotificationId));
            Assert.Equal(0, await repository.GetUnreadCountAsync(firstTenant, firstUser.ToString()));
        }
        finally
        {
            await DeleteIdentityFixtureAsync(dataSource, firstTenant);
            await DeleteIdentityFixtureAsync(dataSource, secondTenant);
        }
    }

    [Fact]
    public async Task Retention_removes_only_expired_dismissed_or_resolved_notifications()
    {
        var connectionString = ConnectionString();
        if (connectionString is null) return;
        await using var dataSource = NpgsqlDataSource.Create(connectionString);
        var tenant = $"notification-retention-{Guid.NewGuid():N}";
        const string recipient = "akshay";
        try
        {
            await CreateTenantAsync(dataSource, tenant);
            var dismissed = await SeedAsync(dataSource, tenant, recipient, "Dismissed", DateTimeOffset.UtcNow.AddDays(-40));
            var resolved = await SeedAsync(dataSource, tenant, recipient, "Resolved", DateTimeOffset.UtcNow.AddDays(-100));
            await SeedAsync(dataSource, tenant, recipient, "Active", DateTimeOffset.UtcNow.AddDays(-100));
            await using (var age = dataSource.CreateCommand("""
                UPDATE user_notifications
                SET dismissed_at = CASE WHEN notification_id = @dismissed THEN now() - interval '40 days' ELSE dismissed_at END,
                    resolved_at = CASE WHEN notification_id = @resolved THEN now() - interval '100 days' ELSE resolved_at END
                WHERE notification_id IN (@dismissed, @resolved)
                """))
            {
                age.Parameters.AddWithValue("dismissed", dismissed);
                age.Parameters.AddWithValue("resolved", resolved);
                await age.ExecuteNonQueryAsync();
            }

            var repository = new PostgreSqlUserNotificationRepository(dataSource);
            var firstBatch = await repository.PurgeExpiredAsync(
                DateTimeOffset.UtcNow.AddDays(-30),
                DateTimeOffset.UtcNow.AddDays(-90),
                1);
            var secondBatch = await repository.PurgeExpiredAsync(
                DateTimeOffset.UtcNow.AddDays(-30),
                DateTimeOffset.UtcNow.AddDays(-90),
                1);

            Assert.Equal(1, firstBatch);
            Assert.Equal(1, secondBatch);
            Assert.Equal("Active", Assert.Single((await repository.ListAsync(tenant, recipient, 100, null)).Items).Title);
        }
        finally
        {
            await DeleteTenantAsync(dataSource, tenant);
        }
    }

    [Fact]
    public async Task Capture_failure_creates_one_urgent_notification_for_the_initiator()
    {
        var connectionString = ConnectionString();
        if (connectionString is null) return;
        await using var dataSource = NpgsqlDataSource.Create(connectionString);
        var fixture = await CreateCaptureFixtureAsync(dataSource);
        try
        {
            var capture = new PostgreSqlCaptureRepository(dataSource);
            Assert.True(await capture.FailAgentSessionAsync(
                fixture.TenantId, fixture.SessionId, "ScannerUnavailable", "The scanner stopped responding."));
            Assert.False(await capture.FailAgentSessionAsync(
                fixture.TenantId, fixture.SessionId, "ScannerUnavailable", "The scanner stopped responding."));

            var inbox = await new PostgreSqlUserNotificationRepository(dataSource)
                .ListAsync(fixture.TenantId, "akshay", 20, null);
            var notification = Assert.Single(inbox.Items);
            Assert.Equal("CaptureFailed", notification.EventType);
            Assert.Equal("Urgent", notification.Severity.ToString());
            Assert.True(notification.RequiresAction);
            Assert.Equal($"/capture?filter=Failed&session={fixture.SessionId}", notification.ActionUrl);
            Assert.Equal(1, inbox.UnreadCount);
        }
        finally
        {
            await DeleteCaptureFixtureAsync(dataSource, fixture);
        }
    }

    [Fact]
    public async Task Terminal_document_processing_failure_notifies_requester_once()
    {
        var connectionString = ConnectionString();
        if (connectionString is null) return;
        await using var dataSource = NpgsqlDataSource.Create(connectionString);
        var tenant = $"notification-job-{Guid.NewGuid():N}";
        var jobId = Guid.NewGuid();
        try
        {
            await CreateTenantAsync(dataSource, tenant);
            var queue = new PostgreSqlDocumentJobQueue(dataSource);
            await queue.EnqueueAsync(new(
                jobId, tenant, "akshay", DocumentJobType.NormalizeDocument,
                "source-object", null, new Dictionary<string, string>(), DateTimeOffset.UtcNow));

            for (var attempt = 1; attempt <= 3; attempt++)
            {
                var job = await queue.DequeueAsync(new HashSet<DocumentJobType> { DocumentJobType.NormalizeDocument });
                Assert.NotNull(job);
                await queue.CompleteAsync(new(
                    job!.JobId, tenant, job.JobType, false, "Failed", null, "NormalizationFailed",
                    "The source document could not be normalized.", DateTimeOffset.UtcNow,
                    job.LeaseId, job.Attempt));
            }

            var inbox = await new PostgreSqlUserNotificationRepository(dataSource)
                .ListAsync(tenant, "akshay", 20, null);
            var notification = Assert.Single(inbox.Items);
            Assert.Equal("DocumentProcessingFailed", notification.EventType);
            Assert.Equal("Urgent", notification.Severity.ToString());
            Assert.Equal("/processing-jobs?status=failed", notification.ActionUrl);
            Assert.Equal(1, inbox.UnreadCount);
        }
        finally
        {
            await using var jobs = dataSource.CreateCommand(
                "DELETE FROM document_processing_jobs WHERE tenant_id = @tenant");
            jobs.Parameters.AddWithValue("tenant", tenant);
            await jobs.ExecuteNonQueryAsync();
            await DeleteTenantAsync(dataSource, tenant);
        }
    }

    private static string? ConnectionString() =>
        Environment.GetEnvironmentVariable("CONTENTVERSE_TEST_POSTGRES");

    private static async Task CreateTenantAsync(NpgsqlDataSource dataSource, string tenantId)
    {
        await using var command = dataSource.CreateCommand("""
            INSERT INTO tenants (tenant_id, display_name, deployment_mode, status)
            VALUES (@tenant, 'Notification test', 'Saas', 'Active')
            """);
        command.Parameters.AddWithValue("tenant", tenantId);
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<Guid> SeedAsync(
        NpgsqlDataSource dataSource,
        string tenantId,
        string recipient,
        string title,
        DateTimeOffset createdAt)
    {
        var eventId = Guid.NewGuid();
        var notificationId = Guid.NewGuid();
        await using var command = dataSource.CreateCommand("""
            INSERT INTO notification_events (
                event_id, tenant_id, event_type, entity_type, entity_id,
                deduplication_key, occurred_at)
            VALUES (@event, @tenant, 'TestNotification', 'TestEntity', @entity,
                    @dedupe, @created);
            INSERT INTO user_notifications (
                notification_id, event_id, tenant_id, recipient_user_id,
                severity, title, message, action_url, requires_action, created_at)
            VALUES (@notification, @event, @tenant, @recipient,
                    'Info', @title, 'Test message', '/notifications', false, @created)
            """);
        command.Parameters.AddWithValue("event", eventId);
        command.Parameters.AddWithValue("notification", notificationId);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("recipient", recipient);
        command.Parameters.AddWithValue("title", title);
        command.Parameters.AddWithValue("entity", notificationId.ToString());
        command.Parameters.AddWithValue("dedupe", $"test:{notificationId}");
        command.Parameters.AddWithValue("created", createdAt);
        await command.ExecuteNonQueryAsync();
        return notificationId;
    }

    private static async Task CreateIdentityFixtureAsync(
        NpgsqlDataSource dataSource, string tenantId, Guid userId, string subject, string email)
    {
        var providerId = $"provider-{Guid.NewGuid():N}";
        await using var command = dataSource.CreateCommand("""
            INSERT INTO tenants (tenant_id, display_name, deployment_mode, status)
            VALUES (@tenant, 'Notification identity test', 'Saas', 'Active');
            INSERT INTO external_identity_providers (
                tenant_id, provider_id, provider_type, display_name, metadata_json,
                is_enabled, version, updated_by)
            VALUES (@tenant, @provider, 'Keycloak', 'Notification identity provider',
                    '{}'::jsonb, true, 1, 'notification-test');
            INSERT INTO users (user_id, tenant_id, display_name, email)
            VALUES (@user, @tenant, 'Akshay', @email);
            INSERT INTO external_user_identities (
                external_identity_id, tenant_id, user_id, provider_id, provider_subject, email)
            VALUES (@identity, @tenant, @user, @provider, @subject, @email);
            """);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("provider", providerId);
        command.Parameters.AddWithValue("user", userId);
        command.Parameters.AddWithValue("identity", Guid.NewGuid());
        command.Parameters.AddWithValue("subject", subject);
        command.Parameters.AddWithValue("email", email);
        await command.ExecuteNonQueryAsync();
    }

    private static async Task DeleteIdentityFixtureAsync(NpgsqlDataSource dataSource, string tenantId)
    {
        await using var command = dataSource.CreateCommand("""
            DELETE FROM notification_events WHERE tenant_id = @tenant;
            DELETE FROM external_user_identities WHERE tenant_id = @tenant;
            DELETE FROM external_identity_providers WHERE tenant_id = @tenant;
            DELETE FROM users WHERE tenant_id = @tenant;
            DELETE FROM tenants WHERE tenant_id = @tenant;
            """);
        command.Parameters.AddWithValue("tenant", tenantId);
        await command.ExecuteNonQueryAsync();
    }

    private static async Task DeleteTenantAsync(NpgsqlDataSource dataSource, string tenantId)
    {
        await using var command = dataSource.CreateCommand("DELETE FROM tenants WHERE tenant_id = @tenant");
        command.Parameters.AddWithValue("tenant", tenantId);
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<CaptureFixture> CreateCaptureFixtureAsync(NpgsqlDataSource dataSource)
    {
        var fixture = new CaptureFixture(
            $"notification-capture-{Guid.NewGuid():N}", $"deployment-{Guid.NewGuid():N}",
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        await using var command = dataSource.CreateCommand("""
            INSERT INTO tenants (tenant_id, display_name, deployment_mode, status)
            VALUES (@tenant, 'Notification capture test', 'Saas', 'Active');
            INSERT INTO deployments (deployment_id, tenant_id, display_name, deployment_mode)
            VALUES (@deployment, @tenant, 'Notification capture test', 'Saas');
            INSERT INTO rooms (room_id, tenant_id, deployment_id, room_code, display_name, data_isolation_mode)
            VALUES (@room, @tenant, @deployment, 'notification-room', 'Notification room', 'SharedDatabase');
            INSERT INTO document_types (
                document_type_id, tenant_id, type_code, lifecycle_status, row_version,
                created_by, updated_by, name, room_scope, allow_multiple_files)
            VALUES (@type, @tenant, 'notification-type', 'Active', 1,
                    'akshay', 'akshay', 'Notification type', 'AllRooms', false);
            INSERT INTO capture_profiles (
                profile_id, tenant_id, name, source_kind, room_id, document_type_id,
                document_name_pattern, automatic_processing_threshold, created_by, updated_by)
            VALUES (@profile, @tenant, 'Notification profile', 'DesktopAgent', @room, @type,
                    'Captured document', 0.95, 'akshay', 'akshay');
            INSERT INTO capture_sessions (
                session_id, tenant_id, profile_id, source_kind, room_id, document_type_id,
                document_type_row_version, document_name_pattern, automatic_processing_threshold,
                initiated_by, agent_token_hash, expires_at)
            VALUES (@session, @tenant, @profile, 'DesktopAgent', @room, @type,
                    1, 'Captured document', 0.95, 'akshay', repeat('a', 64), now() + interval '1 hour')
            """);
        command.Parameters.AddWithValue("tenant", fixture.TenantId);
        command.Parameters.AddWithValue("deployment", fixture.DeploymentId);
        command.Parameters.AddWithValue("room", fixture.RoomId);
        command.Parameters.AddWithValue("type", fixture.DocumentTypeId);
        command.Parameters.AddWithValue("profile", fixture.ProfileId);
        command.Parameters.AddWithValue("session", fixture.SessionId);
        await command.ExecuteNonQueryAsync();
        return fixture;
    }

    private static async Task DeleteCaptureFixtureAsync(NpgsqlDataSource dataSource, CaptureFixture fixture)
    {
        await using var command = dataSource.CreateCommand("""
            DELETE FROM capture_sessions WHERE tenant_id = @tenant;
            DELETE FROM capture_profiles WHERE tenant_id = @tenant;
            DELETE FROM document_types WHERE tenant_id = @tenant;
            DELETE FROM rooms WHERE tenant_id = @tenant;
            DELETE FROM deployments WHERE tenant_id = @tenant;
            DELETE FROM tenants WHERE tenant_id = @tenant
            """);
        command.Parameters.AddWithValue("tenant", fixture.TenantId);
        await command.ExecuteNonQueryAsync();
    }

    private sealed record CaptureFixture(
        string TenantId,
        string DeploymentId,
        Guid RoomId,
        Guid DocumentTypeId,
        Guid ProfileId,
        Guid SessionId);
}
