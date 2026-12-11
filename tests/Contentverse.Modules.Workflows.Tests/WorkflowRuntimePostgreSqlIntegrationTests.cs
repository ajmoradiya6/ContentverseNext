using Contentverse.Infrastructure.PostgreSql;
using Contentverse.Modules.Audit;
using Contentverse.Modules.Notifications;
using Contentverse.Modules.Repository;
using Npgsql;
using NpgsqlTypes;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Contentverse.Modules.Workflows.Tests;

public sealed class WorkflowRuntimePostgreSqlIntegrationTests
{
    [Fact]
    public async Task Small_customer_approval_updates_notifies_completes_and_is_searchable()
    {
        var connectionString = ConnectionString();
        if (connectionString is null) return;
        var schema = $"small_customer_{Guid.NewGuid():N}";
        await using var admin = NpgsqlDataSource.Create(connectionString);
        await using (var create = admin.CreateCommand($"CREATE SCHEMA \"{schema}\""))
            await create.ExecuteNonQueryAsync();
        var scopedConnection = new NpgsqlConnectionStringBuilder(connectionString)
        {
            SearchPath = schema
        }.ConnectionString;
        await using var dataSource = NpgsqlDataSource.Create(scopedConnection);
        var tenantId = $"small-customer-{Guid.NewGuid():N}";
        var deploymentId = $"deployment-{Guid.NewGuid():N}";
        var roomId = Guid.NewGuid();
        var documentTypeId = Guid.NewGuid();
        var workflowId = Guid.NewGuid();
        var documentId = Guid.NewGuid();
        var fieldId = Guid.NewGuid();
        var stageMarkerFieldId = Guid.NewGuid();
        var startId = Guid.NewGuid();
        var metadataId = Guid.NewGuid();
        var contextDecisionId = Guid.NewGuid();
        var approvalId = Guid.NewGuid();
        var notificationId = Guid.NewGuid();
        var endId = Guid.NewGuid();
        var staleContextEndId = Guid.NewGuid();
        var graph = new WorkflowGraphDefinition(
        [
            new(startId, "start", "Start", WorkflowNodeType.Start, 0, 0,
                new Dictionary<string, string>()),
            new(metadataId, "mark-review", "Mark reviewed", WorkflowNodeType.SetMetadata, 100, 0,
                new Dictionary<string, string>
                {
                    ["fieldKey"] = "approval_state",
                    ["fieldValue"] = "Approved"
                }),
            new(contextDecisionId, "verify-current-context", "Verify current metadata",
                WorkflowNodeType.Decision, 150, 0,
                new Dictionary<string, string>
                {
                    ["fieldPoliciesJson"] = """
                        [{"fieldKey":"stage_marker","visible":true,"required":false,
                          "editable":true,"defaultValue":"Entered"}]
                        """
                }),
            new(approvalId, "approve", "Approve document", WorkflowNodeType.Approval, 200, 0,
                new Dictionary<string, string>
                {
                    ["assignmentMode"] = "Legacy",
                    ["assignee"] = "role:Member",
                    ["allowedActions"] = "Approved,Rejected"
                }),
            new(notificationId, "notify-submitter", "Notify submitter",
                WorkflowNodeType.Notification, 300, 0,
                new Dictionary<string, string>
                {
                    ["template"] = "workflow-approved",
                    ["recipient"] = "initiator"
                }),
            new(endId, "end", "Complete", WorkflowNodeType.End, 400, 0,
                new Dictionary<string, string> { ["outcome"] = "Approved" }),
            new(staleContextEndId, "stale-context", "Context was stale", WorkflowNodeType.End,
                400, 100, new Dictionary<string, string> { ["outcome"] = "ContextStale" })
        ],
        [
            new(Guid.NewGuid(), startId, metadataId, null, null),
            new(Guid.NewGuid(), metadataId, contextDecisionId, null, null),
            new(Guid.NewGuid(), contextDecisionId, approvalId, "Current", """
                {"version":1,"logic":"And","rules":[
                  {"field":"metadata.approval_state","operator":"Equals","value":"Approved"},
                  {"field":"metadata.stage_marker","operator":"Equals","value":"Entered"}],
                  "groups":[]}
                """),
            new(Guid.NewGuid(), contextDecisionId, staleContextEndId, "Otherwise",
                "{\"version\":1,\"default\":true}"),
            new(Guid.NewGuid(), approvalId, notificationId, "Approved", null),
            new(Guid.NewGuid(), notificationId, endId, null, null)
        ]);
        var jsonOptions = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        jsonOptions.Converters.Add(new JsonStringEnumConverter());
        try
        {
            await UnifiedDocumentWorkflowPostgreSqlIntegrationTests.CreateFoundationAsync(dataSource);
            await UnifiedDocumentWorkflowPostgreSqlIntegrationTests.ApplyMigrationAsync(dataSource);
            await using (var documentTypes = dataSource.CreateCommand("""
                ALTER TABLE document_types
                    ADD COLUMN type_code text NOT NULL DEFAULT 'simple-document',
                    ADD COLUMN lifecycle_status text NOT NULL DEFAULT 'Active',
                    ADD COLUMN row_version bigint NOT NULL DEFAULT 1,
                    ADD COLUMN name text NOT NULL DEFAULT 'Simple Document',
                    ADD COLUMN description text NULL,
                    ADD COLUMN icon_key text NULL,
                    ADD COLUMN room_scope text NOT NULL DEFAULT 'AllRooms',
                    ADD COLUMN naming_pattern text NULL,
                    ADD COLUMN allow_multiple_files boolean NOT NULL DEFAULT false,
                    ADD COLUMN maximum_document_size_bytes bigint NULL,
                    ADD COLUMN default_workflow_id uuid NULL,
                    ADD COLUMN created_at timestamptz NOT NULL DEFAULT now(),
                    ADD COLUMN updated_at timestamptz NOT NULL DEFAULT now();
                CREATE TABLE document_type_rooms (
                    document_type_id uuid NOT NULL, room_id uuid NOT NULL);
                CREATE TABLE document_type_fields (
                    document_type_id uuid NOT NULL, field_id uuid NOT NULL,
                    field_key text NOT NULL, label text NOT NULL, field_type text NOT NULL,
                    ordinal integer NOT NULL, is_required boolean NOT NULL,
                    is_searchable boolean NOT NULL, is_sensitive boolean NOT NULL,
                    uniqueness_scope text NOT NULL, default_value text NULL,
                    options_json jsonb NOT NULL DEFAULT '[]', help_text text NULL,
                    is_retired boolean NOT NULL DEFAULT false);
                """))
                await documentTypes.ExecuteNonQueryAsync();
            await using (var seed = dataSource.CreateCommand("""
                INSERT INTO tenants VALUES (@tenant);
                INSERT INTO deployments VALUES (@deployment, @tenant);
                INSERT INTO rooms (room_id, tenant_id, deployment_id, display_name)
                VALUES (@room, @tenant, @deployment, 'Small customer room');
                INSERT INTO document_types (document_type_id, tenant_id)
                VALUES (@type, @tenant);
                INSERT INTO document_type_fields (
                    document_type_id, field_id, field_key, label, field_type, ordinal,
                    is_required, is_searchable, is_sensitive, uniqueness_scope)
                VALUES
                    (@type, @field, 'approval_state', 'Approval state', 'Text', 0,
                     false, true, false, 'None'),
                    (@type, @stage_marker_field, 'stage_marker', 'Stage marker', 'Text', 1,
                     false, true, false, 'None');
                INSERT INTO workflows (
                    workflow_id, tenant_id, workflow_code, lifecycle_status,
                    active_version, row_version, created_by, updated_by)
                VALUES (@workflow, @tenant, 'single-approval', 'Active', 1, 1,
                    'submitter', 'submitter');
                INSERT INTO workflow_versions (
                    workflow_id, version_number, version_status, name, graph_json,
                    created_by, updated_by, room_scope)
                VALUES (@workflow, 1, 'Active', 'Single approval', @graph,
                    'submitter', 'submitter', 'AllRooms');
                INSERT INTO document_type_workflow_assignments (
                    document_type_id, workflow_id, workflow_version_number, assigned_by)
                VALUES (@type, @workflow, 1, 'submitter');
                INSERT INTO documents (
                    document_id, tenant_id, name, content_type, size_bytes, room_id,
                    status, created_by, document_type_id, document_type_code,
                    document_type_name, document_type_row_version,
                    selected_workflow_id, selected_workflow_version_number)
                VALUES (@document, @tenant, 'Uploaded approval.pdf', 'application/pdf',
                    4096, @room, 'Active', 'submitter', @type, 'simple-document',
                    'Simple Document', 1, @workflow, 1);
                INSERT INTO document_metadata_values (
                    document_id, tenant_id, room_id, document_type_id, field_id,
                    field_key, field_label, field_type, value_json, is_searchable,
                    is_sensitive, uniqueness_scope)
                VALUES (@document, @tenant, @room, @type, @field,
                    'approval_state', 'Approval state', 'Text', '"Pending"'::jsonb,
                    true, false, 'None');
                """))
            {
                seed.Parameters.AddWithValue("tenant", tenantId);
                seed.Parameters.AddWithValue("deployment", deploymentId);
                seed.Parameters.AddWithValue("room", roomId);
                seed.Parameters.AddWithValue("type", documentTypeId);
                seed.Parameters.AddWithValue("workflow", workflowId);
                seed.Parameters.AddWithValue("document", documentId);
                seed.Parameters.AddWithValue("field", fieldId);
                seed.Parameters.AddWithValue("stage_marker_field", stageMarkerFieldId);
                seed.Parameters.Add("graph", NpgsqlDbType.Jsonb).Value =
                    JsonSerializer.Serialize(graph, jsonOptions);
                await seed.ExecuteNonQueryAsync();
            }

            var runtime = new PostgreSqlWorkflowRuntimeRepository(dataSource);
            var started = await runtime.StartForDocumentAsync(new(
                tenantId, roomId, documentId, "Uploaded approval.pdf", documentTypeId,
                "submitter", WorkflowStartSource.DocumentCreated));
            Assert.NotNull(started);
            Assert.Equal(WorkflowInstanceStatus.Running, started!.Status);
            var task = Assert.Single(await runtime.ListMyTasksAsync(
                tenantId, "submitter", null, new HashSet<string> { "Member" }));
            Assert.Equal("Approve document", task.NodeName);
            var completedTask = await runtime.CompleteWorkItemAsync(new(
                tenantId, task.WorkItemId, "submitter", null,
                new HashSet<string> { "Member" },
                "Approved", "Reviewed", task.RowVersion));
            Assert.Equal(WorkflowWorkItemStatus.Completed, completedTask.Status);
            await using (var instanceCheck = dataSource.CreateCommand("""
                SELECT status, final_outcome FROM workflow_instances
                WHERE tenant_id = @tenant AND workflow_instance_id = @instance
                """))
            {
                instanceCheck.Parameters.AddWithValue("tenant", tenantId);
                instanceCheck.Parameters.AddWithValue("instance", started.WorkflowInstanceId);
                await using var instanceReader = await instanceCheck.ExecuteReaderAsync();
                Assert.True(await instanceReader.ReadAsync());
                Assert.Equal("Completed", instanceReader.GetString(0));
                Assert.Equal("Approved", instanceReader.GetString(1));
            }

            await using (var check = dataSource.CreateCommand("""
                SELECT metadata.value_json #>> '{}',
                       (SELECT marker.value_json #>> '{}'
                        FROM document_metadata_values marker
                        WHERE marker.tenant_id = document.tenant_id
                          AND marker.document_id = document.document_id
                          AND marker.field_key = 'stage_marker'),
                       outbox.template_key,
                       outbox.payload_json ->> 'recipient', document.size_bytes
                FROM documents document
                JOIN document_metadata_values metadata
                  ON metadata.tenant_id = document.tenant_id
                 AND metadata.document_id = document.document_id
                 AND metadata.field_key = 'approval_state'
                JOIN workflow_notification_outbox outbox
                  ON outbox.tenant_id = document.tenant_id
                 AND outbox.workflow_instance_id = @instance
                 AND outbox.node_id = @notification
                WHERE document.tenant_id = @tenant AND document.document_id = @document
                """))
            {
                check.Parameters.AddWithValue("instance", started.WorkflowInstanceId);
                check.Parameters.AddWithValue("notification", notificationId);
                check.Parameters.AddWithValue("tenant", tenantId);
                check.Parameters.AddWithValue("document", documentId);
                await using var reader = await check.ExecuteReaderAsync();
                Assert.True(await reader.ReadAsync());
                Assert.Equal("Approved", reader.GetString(0));
                Assert.Equal("Entered", reader.GetString(1));
                Assert.Equal("workflow-approved", reader.GetString(2));
                Assert.Equal("initiator", reader.GetString(3));
                Assert.Equal(4096, reader.GetInt64(4));
            }

            var search = await new PostgreSqlAdvancedSearchRepository(dataSource).SearchAsync(
                tenantId,
                new(new(roomId, documentTypeId, null, "Active", null, null,
                    [new("approval_state", AdvancedSearchOperator.Equals, "Approved")]), 0, 20));
            Assert.Equal(1, search.Total);
            Assert.Equal(documentId, Assert.Single(search.Items).DocumentId);
        }
        finally
        {
            await dataSource.DisposeAsync();
            await using var drop = admin.CreateCommand($"DROP SCHEMA \"{schema}\" CASCADE");
            await drop.ExecuteNonQueryAsync();
        }
    }

    [Fact]
    public async Task Concurrent_task_updates_have_one_winner()
    {
        var connectionString = ConnectionString();
        if (connectionString is null) return;
        await using var dataSource = NpgsqlDataSource.Create(connectionString);
        var fixture = await CreateRuntimeFixtureAsync(dataSource);
        try
        {
            var runtime = new PostgreSqlWorkflowRuntimeRepository(dataSource);
            var command = new UpdateWorkflowTaskQueueStateCommand(
                fixture.TenantId, fixture.WorkItemId, "assigned-user", null,
                new HashSet<string>(), WorkflowTaskQueueState.Review, 1);
            var attempts = await Task.WhenAll(
                CaptureAsync(() => runtime.UpdateTaskQueueStateAsync(command).AsTask()),
                CaptureAsync(() => runtime.UpdateTaskQueueStateAsync(command).AsTask()));

            Assert.Single(attempts, result => result.Value is not null);
            Assert.Single(attempts, result => result.Error is WorkflowConcurrencyException);
        }
        finally
        {
            await DeleteRuntimeFixtureAsync(dataSource, fixture);
        }
    }

    [Fact]
    public async Task Concurrent_sla_workers_claim_an_overdue_decision_once()
    {
        var connectionString = ConnectionString();
        if (connectionString is null) return;
        await using var dataSource = NpgsqlDataSource.Create(connectionString);
        var fixture = await CreateRuntimeFixtureAsync(dataSource);
        var groupId = Guid.NewGuid();
        var actionId = Guid.NewGuid();
        try
        {
            await using (var seed = dataSource.CreateCommand("""
                INSERT INTO workflow_task_groups (
                    task_group_id, tenant_id, workflow_instance_id, node_id, node_name,
                    node_type, assignment_mode, completion_rule, rejection_rule,
                    participant_snapshot_json, status)
                SELECT @group, wi.tenant_id, wi.workflow_instance_id, wi.node_id, wi.node_name,
                       wi.node_type, 'Users', 'AnyOne', 'AnyRejects', '[]'::jsonb, 'Active'
                FROM workflow_work_items wi
                WHERE wi.tenant_id = @tenant AND wi.work_item_id = @work_item;
                UPDATE workflow_work_items SET task_group_id = @group
                WHERE tenant_id = @tenant AND work_item_id = @work_item;
                INSERT INTO workflow_task_sla_actions (
                    sla_action_id, tenant_id, workflow_instance_id, task_group_id,
                    node_id, node_name, action_type, template_key, recipient,
                    due_at, configured_by, iteration_number)
                SELECT @action, wi.tenant_id, wi.workflow_instance_id, @group,
                       wi.node_id, wi.node_name, 'AutoApprove', 'workflow-task-overdue',
                       'initiator', now() - interval '1 minute', 'integration-admin', 1
                FROM workflow_work_items wi
                WHERE wi.tenant_id = @tenant AND wi.work_item_id = @work_item;
                """))
            {
                seed.Parameters.AddWithValue("group", groupId);
                seed.Parameters.AddWithValue("action", actionId);
                seed.Parameters.AddWithValue("tenant", fixture.TenantId);
                seed.Parameters.AddWithValue("work_item", fixture.WorkItemId);
                await seed.ExecuteNonQueryAsync();
            }

            var claims = await Task.WhenAll(
                ClaimSlaAsync(dataSource, fixture.TenantId, "sla-worker-a"),
                ClaimSlaAsync(dataSource, fixture.TenantId, "sla-worker-b"));

            Assert.Single(claims, claim => claim == actionId);
            Assert.Single(claims, claim => claim is null);
        }
        finally
        {
            await DeleteRuntimeFixtureAsync(dataSource, fixture);
        }
    }

    [Fact]
    public async Task Duplicate_document_runtime_is_rejected_by_database_contract()
    {
        var connectionString = ConnectionString();
        if (connectionString is null) return;
        await using var dataSource = NpgsqlDataSource.Create(connectionString);
        var fixture = await CreateRuntimeFixtureAsync(dataSource);
        try
        {
            var error = await Assert.ThrowsAsync<PostgresException>(async () =>
            {
                await using var duplicate = dataSource.CreateCommand("""
                    INSERT INTO workflow_instances (
                        workflow_instance_id, tenant_id, room_id, document_id,
                        document_type_id, workflow_id, workflow_version_number,
                        workflow_name, document_name, status, started_by)
                    VALUES (@instance, @tenant, @room, @document, @type, @workflow,
                            1, 'Integration workflow', 'Integration document',
                            'Running', 'integration-test')
                    """);
                duplicate.Parameters.AddWithValue("instance", Guid.NewGuid());
                duplicate.Parameters.AddWithValue("tenant", fixture.TenantId);
                duplicate.Parameters.AddWithValue("room", fixture.RoomId);
                duplicate.Parameters.AddWithValue("document", fixture.DocumentId);
                duplicate.Parameters.AddWithValue("type", fixture.DocumentTypeId);
                duplicate.Parameters.AddWithValue("workflow", fixture.WorkflowId);
                await duplicate.ExecuteNonQueryAsync();
            });
            Assert.Equal(PostgresErrorCodes.UniqueViolation, error.SqlState);
        }
        finally
        {
            await DeleteRuntimeFixtureAsync(dataSource, fixture);
        }
    }

    [Fact]
    public async Task Health_snapshot_meets_representative_backlog_baseline()
    {
        var connectionString = ConnectionString();
        if (connectionString is null) return;
        await using var dataSource = NpgsqlDataSource.Create(connectionString);
        var tenant = $"runtime-volume-{Guid.NewGuid():N}";
        try
        {
            await CreateTenantAsync(dataSource, tenant);
            await using (var seed = dataSource.CreateCommand("""
                INSERT INTO email_notification_jobs (
                    notification_id, tenant_id, requested_by_user_id, idempotency_key,
                    to_addresses_json, subject, body, body_format, status, max_attempts)
                SELECT gen_random_uuid(), @tenant, 'volume-test', 'volume:' || value,
                       '["volume@example.com"]'::jsonb, 'Volume test', 'Body',
                       'PlainText', 'Queued', 5
                FROM generate_series(1, 500) value
                """))
            {
                seed.Parameters.AddWithValue("tenant", tenant);
                await seed.ExecuteNonQueryAsync();
            }

            var runtime = new PostgreSqlWorkflowRuntimeRepository(dataSource);
            var started = System.Diagnostics.Stopwatch.StartNew();
            var health = await runtime.GetRuntimeHealthAsync(tenant);
            started.Stop();

            Assert.Equal(500, health.QueuedEmailCount);
            Assert.True(started.Elapsed < TimeSpan.FromSeconds(5),
                $"Health snapshot took {started.Elapsed.TotalMilliseconds:n0} ms.");
        }
        finally
        {
            await DeleteTenantAsync(dataSource, tenant);
        }
    }

    [Fact]
    public async Task Health_snapshot_is_tenant_isolated()
    {
        var connectionString = ConnectionString();
        if (connectionString is null) return;
        await using var dataSource = NpgsqlDataSource.Create(connectionString);
        var first = $"runtime-health-a-{Guid.NewGuid():N}";
        var second = $"runtime-health-b-{Guid.NewGuid():N}";
        try
        {
            await CreateTenantAsync(dataSource, first);
            await CreateTenantAsync(dataSource, second);
            var queue = new PostgreSqlEmailNotificationQueue(dataSource);
            await queue.EnqueueAsync(Notification(first, 3));
            var secondReceipt = await queue.EnqueueAsync(Notification(second, 1));
            await SetStatusAsync(dataSource, secondReceipt.NotificationId, "DeadLettered");

            var runtime = new PostgreSqlWorkflowRuntimeRepository(dataSource);
            var firstHealth = await runtime.GetRuntimeHealthAsync(first);
            var secondHealth = await runtime.GetRuntimeHealthAsync(second);

            Assert.Equal(1, firstHealth.QueuedEmailCount);
            Assert.Equal(0, firstHealth.DeadLetteredEmailCount);
            Assert.Equal(0, secondHealth.QueuedEmailCount);
            Assert.Equal(1, secondHealth.DeadLetteredEmailCount);
        }
        finally
        {
            await DeleteTenantAsync(dataSource, first);
            await DeleteTenantAsync(dataSource, second);
        }
    }

    [Fact]
    public async Task Notification_delivery_health_reports_tenant_scoped_aggregates_without_message_content()
    {
        var connectionString = ConnectionString();
        if (connectionString is null) return;
        await using var dataSource = NpgsqlDataSource.Create(connectionString);
        var tenant = $"notification-health-{Guid.NewGuid():N}";
        var otherTenant = $"notification-health-other-{Guid.NewGuid():N}";
        try
        {
            await CreateTenantAsync(dataSource, tenant);
            await CreateTenantAsync(dataSource, otherTenant);
            var queue = new PostgreSqlEmailNotificationQueue(dataSource);
            var queued = await queue.EnqueueAsync(Notification(tenant, 3));
            var failed = await queue.EnqueueAsync(Notification(tenant, 3));
            var delivered = await queue.EnqueueAsync(Notification(tenant, 3));
            await queue.EnqueueAsync(Notification(otherTenant, 3));
            await using (var seed = dataSource.CreateCommand("""
                UPDATE email_notification_jobs
                SET status = CASE
                        WHEN notification_id = @failed THEN 'DeadLettered'
                        WHEN notification_id = @delivered THEN 'Succeeded'
                        ELSE status END,
                    last_error_code = CASE WHEN notification_id = @failed THEN 'SmtpRejected' ELSE NULL END,
                    sent_at = CASE WHEN notification_id = @delivered THEN now() ELSE NULL END
                WHERE notification_id IN (@failed, @delivered);
                INSERT INTO notification_events (
                    event_id, tenant_id, event_type, entity_type, entity_id, deduplication_key)
                VALUES (@event, @tenant, 'HealthTest', 'Test', CAST(@event AS text), CAST(@event AS text));
                INSERT INTO user_notifications (
                    notification_id, event_id, tenant_id, recipient_user_id, severity,
                    title, message, action_url, requires_action)
                VALUES (@in_app, @event, @tenant, 'health-user', 'Urgent',
                    'Health aggregate test', 'Sensitive message is not returned', '/notifications', true);
                """))
            {
                seed.Parameters.AddWithValue("failed", failed.NotificationId);
                seed.Parameters.AddWithValue("delivered", delivered.NotificationId);
                seed.Parameters.AddWithValue("event", Guid.NewGuid());
                seed.Parameters.AddWithValue("in_app", Guid.NewGuid());
                seed.Parameters.AddWithValue("tenant", tenant);
                await seed.ExecuteNonQueryAsync();
            }

            var health = await queue.GetHealthAsync(tenant);
            Assert.Equal(1, health.GeneratedLast24Hours);
            Assert.Equal(1, health.UnreadInApp);
            Assert.Equal(1, health.ActionRequiredInApp);
            Assert.Equal(1, health.QueuedEmails);
            Assert.Equal(1, health.DeadLetteredEmails);
            Assert.Equal(1, health.DeliveredLast24Hours);
            Assert.Equal("SmtpRejected", health.LastFailureCode);
            Assert.NotNull(health.OldestPendingEmailAt);
            Assert.Equal(queued.CreatedAt.ToUnixTimeSeconds(), health.OldestPendingEmailAt!.Value.ToUnixTimeSeconds());
        }
        finally
        {
            await DeleteTenantAsync(dataSource, tenant);
            await DeleteTenantAsync(dataSource, otherTenant);
        }
    }

    [Fact]
    public async Task Notification_lease_has_one_winner_and_bounded_retry_dead_letters()
    {
        var connectionString = ConnectionString();
        if (connectionString is null) return;
        await using var dataSource = NpgsqlDataSource.Create(connectionString);
        var tenant = $"runtime-lease-{Guid.NewGuid():N}";
        try
        {
            await CreateTenantAsync(dataSource, tenant);
            var queue = new PostgreSqlEmailNotificationQueue(dataSource);
            var receipt = await queue.EnqueueAsync(Notification(tenant, 2));
            await PrioritizeAsync(dataSource, receipt.NotificationId);
            var claims = await Task.WhenAll(
                queue.DequeueAsync("worker-a", TimeSpan.FromMinutes(5)).AsTask(),
                queue.DequeueAsync("worker-b", TimeSpan.FromMinutes(5)).AsTask());

            var winner = Assert.Single(claims, job => job is not null)!;
            var owner = claims[0] is not null ? "worker-a" : "worker-b";
            var retry = await queue.MarkFailedAsync(winner.TenantId, winner.NotificationId, owner,
                winner.Attempts,
                EmailDeliveryResult.Transient("Temporary", "Retry test"), TimeSpan.Zero);
            Assert.Equal(EmailNotificationStatus.RetryScheduled, retry.Status);

            var secondClaim = await queue.DequeueAsync("worker-c", TimeSpan.FromMinutes(5));
            Assert.NotNull(secondClaim);
            var terminal = await queue.MarkFailedAsync(secondClaim!.TenantId,
                secondClaim.NotificationId, "worker-c", secondClaim.Attempts,
                EmailDeliveryResult.Transient("Temporary", "Retry exhausted"), TimeSpan.Zero);
            Assert.Equal(receipt.NotificationId, terminal.NotificationId);
            Assert.Equal(EmailNotificationStatus.DeadLettered, terminal.Status);
            Assert.Equal(2, terminal.Attempts);
        }
        finally
        {
            await DeleteTenantAsync(dataSource, tenant);
        }
    }

    private static string? ConnectionString() =>
        Environment.GetEnvironmentVariable("CONTENTVERSE_TEST_POSTGRES");

    private static QueueEmailNotificationCommand Notification(string tenantId, int maxAttempts) => new(
        Guid.NewGuid(), tenantId, null, "integration-test", $"runtime:{Guid.NewGuid():N}", null,
        ["runtime-test@example.com"], [], [], "Runtime integration test", "Test body",
        EmailBodyFormat.PlainText, maxAttempts, DateTimeOffset.UtcNow);

    private static async Task CreateTenantAsync(NpgsqlDataSource dataSource, string tenantId)
    {
        await using var command = dataSource.CreateCommand("""
            INSERT INTO tenants (tenant_id, display_name, deployment_mode, status)
            VALUES (@tenant, 'Workflow runtime integration', 'Saas', 'Active')
            """);
        command.Parameters.AddWithValue("tenant", tenantId);
        await command.ExecuteNonQueryAsync();
    }

    private static async Task PrioritizeAsync(NpgsqlDataSource dataSource, Guid notificationId)
    {
        await using var command = dataSource.CreateCommand("""
            UPDATE email_notification_jobs
            SET available_at = '2000-01-01T00:00:00Z', created_at = '2000-01-01T00:00:00Z'
            WHERE notification_id = @id
            """);
        command.Parameters.AddWithValue("id", notificationId);
        await command.ExecuteNonQueryAsync();
    }

    private static async Task SetStatusAsync(
        NpgsqlDataSource dataSource, Guid notificationId, string status)
    {
        await using var command = dataSource.CreateCommand("""
            UPDATE email_notification_jobs SET status = @status
            WHERE notification_id = @id
            """);
        command.Parameters.AddWithValue("id", notificationId);
        command.Parameters.AddWithValue("status", status);
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<(WorkflowWorkItem? Value, Exception? Error)> CaptureAsync(
        Func<Task<WorkflowWorkItem>> action)
    {
        try { return (await action(), null); }
        catch (Exception error) { return (null, error); }
    }

    private static async Task<Guid?> ClaimSlaAsync(
        NpgsqlDataSource dataSource, string tenantId, string workerId)
    {
        await using var connection = await dataSource.OpenConnectionAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        await using var command = new NpgsqlCommand("""
            WITH due AS (
                SELECT sla_action_id FROM workflow_task_sla_actions
                WHERE tenant_id = @tenant AND status = 'Pending' AND due_at <= now()
                ORDER BY due_at FOR UPDATE SKIP LOCKED LIMIT 1)
            UPDATE workflow_task_sla_actions action
            SET status = 'Processing', locked_by = @worker, locked_at = now(), attempts = attempts + 1
            FROM due WHERE action.sla_action_id = due.sla_action_id
            RETURNING action.sla_action_id
            """, connection, transaction);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("worker", workerId);
        var value = await command.ExecuteScalarAsync();
        await transaction.CommitAsync();
        return value is Guid id ? id : null;
    }

    private static async Task<RuntimeFixture> CreateRuntimeFixtureAsync(NpgsqlDataSource dataSource)
    {
        var fixture = new RuntimeFixture(
            $"runtime-fixture-{Guid.NewGuid():N}", $"deployment-{Guid.NewGuid():N}",
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        await using var command = dataSource.CreateCommand("""
            INSERT INTO tenants (tenant_id, display_name, deployment_mode, status)
            VALUES (@tenant, 'Runtime fixture', 'Saas', 'Active');
            INSERT INTO deployments (deployment_id, tenant_id, display_name, deployment_mode)
            VALUES (@deployment, @tenant, 'Runtime fixture', 'Saas');
            INSERT INTO rooms (room_id, tenant_id, deployment_id, room_code, display_name, data_isolation_mode)
            VALUES (@room, @tenant, @deployment, 'runtime-room', 'Runtime room', 'SharedDatabase');
            INSERT INTO document_types (
                document_type_id, tenant_id, type_code, lifecycle_status, row_version,
                created_by, updated_by, name, room_scope, allow_multiple_files)
            VALUES (@type, @tenant, 'runtime-type', 'Active', 1,
                    'integration-test', 'integration-test', 'Runtime type', 'AllRooms', false);
            INSERT INTO workflows (
                workflow_id, tenant_id, workflow_code, lifecycle_status, active_version,
                row_version, created_by, updated_by)
            VALUES (@workflow, @tenant, 'runtime-workflow', 'Active', 1, 1,
                    'integration-test', 'integration-test');
            INSERT INTO workflow_versions (
                workflow_id, version_number, version_status, name, graph_json,
                created_by, updated_by, room_scope)
            VALUES (@workflow, 1, 'Active', 'Integration workflow',
                    '{"nodes":[],"edges":[]}'::jsonb,
                    'integration-test', 'integration-test', 'AllRooms');
            INSERT INTO documents (
                document_id, tenant_id, name, content_type, size_bytes, room_id,
                status, created_by, document_type_id, document_type_code,
                document_type_name, document_type_row_version)
            VALUES (@document, @tenant, 'Integration document', 'application/pdf', 0,
                    @room, 'Active', 'integration-test', @type, 'runtime-type',
                    'Runtime type', 1);
            INSERT INTO workflow_instances (
                workflow_instance_id, tenant_id, room_id, document_id,
                document_type_id, workflow_id, workflow_version_number,
                workflow_name, document_name, status, started_by)
            VALUES (@instance, @tenant, @room, @document, @type, @workflow, 1,
                    'Integration workflow', 'Integration document', 'Running', 'integration-test');
            INSERT INTO workflow_work_items (
                work_item_id, tenant_id, workflow_instance_id, document_id, room_id,
                node_id, node_name, node_type, assigned_user_id, status)
            VALUES (@work_item, @tenant, @instance, @document, @room, @node,
                    'Review', 'Approval', 'assigned-user', 'Open');
            """);
        command.Parameters.AddWithValue("tenant", fixture.TenantId);
        command.Parameters.AddWithValue("deployment", fixture.DeploymentId);
        command.Parameters.AddWithValue("room", fixture.RoomId);
        command.Parameters.AddWithValue("type", fixture.DocumentTypeId);
        command.Parameters.AddWithValue("workflow", fixture.WorkflowId);
        command.Parameters.AddWithValue("document", fixture.DocumentId);
        command.Parameters.AddWithValue("instance", fixture.InstanceId);
        command.Parameters.AddWithValue("work_item", fixture.WorkItemId);
        command.Parameters.AddWithValue("node", Guid.NewGuid());
        await command.ExecuteNonQueryAsync();
        return fixture;
    }

    private static async Task DeleteRuntimeFixtureAsync(NpgsqlDataSource dataSource, RuntimeFixture fixture)
    {
        await using var command = dataSource.CreateCommand("""
            DELETE FROM workflow_instances WHERE tenant_id = @tenant;
            DELETE FROM documents WHERE tenant_id = @tenant;
            DELETE FROM workflows WHERE tenant_id = @tenant;
            DELETE FROM document_types WHERE tenant_id = @tenant;
            DELETE FROM rooms WHERE tenant_id = @tenant;
            DELETE FROM deployments WHERE tenant_id = @tenant;
            DELETE FROM tenants WHERE tenant_id = @tenant;
            """);
        command.Parameters.AddWithValue("tenant", fixture.TenantId);
        await command.ExecuteNonQueryAsync();
    }

    private sealed record RuntimeFixture(
        string TenantId,
        string DeploymentId,
        Guid RoomId,
        Guid DocumentTypeId,
        Guid WorkflowId,
        Guid DocumentId,
        Guid InstanceId,
        Guid WorkItemId);

    private static async Task DeleteTenantAsync(NpgsqlDataSource dataSource, string tenantId)
    {
        await using (var jobs = dataSource.CreateCommand(
            "DELETE FROM email_notification_jobs WHERE tenant_id = @tenant"))
        {
            jobs.Parameters.AddWithValue("tenant", tenantId);
            await jobs.ExecuteNonQueryAsync();
        }
        await using var tenant = dataSource.CreateCommand(
            "DELETE FROM tenants WHERE tenant_id = @tenant");
        tenant.Parameters.AddWithValue("tenant", tenantId);
        await tenant.ExecuteNonQueryAsync();
    }
}
