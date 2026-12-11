using Contentverse.Infrastructure.PostgreSql;
using Contentverse.Modules.Audit;
using Contentverse.Modules.Workflows;
using Npgsql;
using NpgsqlTypes;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Contentverse.Modules.Workflows.Tests;

public sealed class UnifiedDocumentWorkflowPostgreSqlIntegrationTests
{
    [Fact]
    public async Task Existing_document_without_selected_workflow_remains_usable_without_advanced_records()
    {
        var connectionString = Environment.GetEnvironmentVariable("CONTENTVERSE_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connectionString)) return;
        var schema = $"existing_customer_{Guid.NewGuid():N}";
        await using var admin = NpgsqlDataSource.Create(connectionString);
        await using (var create = admin.CreateCommand($"CREATE SCHEMA \"{schema}\""))
            await create.ExecuteNonQueryAsync();
        try
        {
            var scopedConnection = new NpgsqlConnectionStringBuilder(connectionString)
            {
                SearchPath = schema
            }.ConnectionString;
            await using var dataSource = NpgsqlDataSource.Create(scopedConnection);
            await CreateFoundationAsync(dataSource);
            await ApplyMigrationAsync(dataSource);
            var fixture = await SeedAsync(dataSource);
            var legacyDocumentId = Guid.NewGuid();
            await using (var seed = dataSource.CreateCommand("""
                INSERT INTO documents (
                    document_id, tenant_id, room_id, name, status, content_type,
                    size_bytes, created_by, document_type_id, document_type_code,
                    document_type_name, document_type_row_version,
                    selected_workflow_id, selected_workflow_version_number)
                VALUES (@document, @tenant, @room, 'Existing customer document',
                    'Active', 'application/pdf', 1024, 'existing-user', @type,
                    'insurance-claim', 'Insurance Claim', 1, NULL, NULL)
                """))
            {
                seed.Parameters.AddWithValue("document", legacyDocumentId);
                seed.Parameters.AddWithValue("tenant", fixture.TenantId);
                seed.Parameters.AddWithValue("room", fixture.RoomId);
                seed.Parameters.AddWithValue("type", fixture.DocumentTypeId);
                await seed.ExecuteNonQueryAsync();
            }

            var runtime = new PostgreSqlWorkflowRuntimeRepository(dataSource);
            var started = await runtime.StartForDocumentAsync(new(
                fixture.TenantId, fixture.RoomId, legacyDocumentId,
                "Existing customer document", fixture.DocumentTypeId, "existing-user"));
            Assert.Null(started);
            Assert.Null(await runtime.FindForDocumentAsync(fixture.TenantId, legacyDocumentId));

            var unified = await new PostgreSqlUnifiedDocumentWorkflowRepository(dataSource)
                .FindForDocumentAsync(fixture.TenantId, legacyDocumentId);
            Assert.NotNull(unified);
            Assert.Null(unified!.Projection);
            Assert.Empty(unified.Participants);
            Assert.Empty(unified.EvidenceRequirements);
            Assert.Empty(unified.ExternalRequests);
            Assert.Empty(unified.Communications);

            await using var check = dataSource.CreateCommand("""
                SELECT d.name, d.status, d.size_bytes,
                       (SELECT count(*) FROM workflow_instances instance
                        WHERE instance.tenant_id = d.tenant_id
                          AND instance.document_id = d.document_id)
                FROM documents d
                WHERE d.tenant_id = @tenant AND d.document_id = @document
                """);
            check.Parameters.AddWithValue("tenant", fixture.TenantId);
            check.Parameters.AddWithValue("document", legacyDocumentId);
            await using var reader = await check.ExecuteReaderAsync();
            Assert.True(await reader.ReadAsync());
            Assert.Equal("Existing customer document", reader.GetString(0));
            Assert.Equal("Active", reader.GetString(1));
            Assert.Equal(1024, reader.GetInt64(2));
            Assert.Equal(0, reader.GetInt64(3));
        }
        finally
        {
            await using var drop = admin.CreateCommand($"DROP SCHEMA \"{schema}\" CASCADE");
            await drop.ExecuteNonQueryAsync();
        }
    }

    [Fact]
    public async Task Integration_queue_upserts_missing_governed_field_and_maps_participant_atomically()
    {
        var connectionString = Environment.GetEnvironmentVariable("CONTENTVERSE_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connectionString)) return;
        var schema = $"integration_mapping_{Guid.NewGuid():N}";
        await using var admin = NpgsqlDataSource.Create(connectionString);
        await using (var create = admin.CreateCommand($"CREATE SCHEMA \"{schema}\""))
            await create.ExecuteNonQueryAsync();
        try
        {
            var scopedConnection = new NpgsqlConnectionStringBuilder(connectionString)
            {
                SearchPath = schema
            }.ConnectionString;
            await using var dataSource = NpgsqlDataSource.Create(scopedConnection);
            await CreateFoundationAsync(dataSource);
            await ApplyMigrationAsync(dataSource);
            var fixture = await SeedAsync(dataSource);
            var connectionId = Guid.NewGuid();
            var participantId = Guid.NewGuid();
            var fieldId = Guid.NewGuid();
            var jobId = Guid.NewGuid();
            await using (var arrange = dataSource.CreateCommand("""
                ALTER TABLE document_types
                    ADD COLUMN type_code text NOT NULL DEFAULT 'insurance-claim',
                    ADD COLUMN lifecycle_status text NOT NULL DEFAULT 'Active',
                    ADD COLUMN row_version bigint NOT NULL DEFAULT 1,
                    ADD COLUMN name text NOT NULL DEFAULT 'Insurance Claim',
                    ADD COLUMN description text NULL,
                    ADD COLUMN icon_key text NULL,
                    ADD COLUMN room_scope text NOT NULL DEFAULT 'AllRooms',
                    ADD COLUMN naming_pattern text NULL,
                    ADD COLUMN allow_multiple_files boolean NOT NULL DEFAULT true,
                    ADD COLUMN maximum_document_size_bytes bigint NULL,
                    ADD COLUMN default_workflow_id uuid NULL,
                    ADD COLUMN created_at timestamptz NOT NULL DEFAULT now(),
                    ADD COLUMN updated_at timestamptz NOT NULL DEFAULT now();
                CREATE TABLE document_type_rooms (
                    document_type_id uuid NOT NULL, room_id uuid NOT NULL);
                ALTER TABLE document_type_fields
                    ADD COLUMN label text NOT NULL DEFAULT 'Field',
                    ADD COLUMN ordinal integer NOT NULL DEFAULT 0, ADD COLUMN is_required boolean NOT NULL DEFAULT false,
                    ADD COLUMN is_searchable boolean NOT NULL DEFAULT true, ADD COLUMN is_sensitive boolean NOT NULL DEFAULT false,
                    ADD COLUMN uniqueness_scope text NOT NULL DEFAULT 'None', ADD COLUMN default_value text NULL,
                    ADD COLUMN options_json jsonb NOT NULL DEFAULT '[]', ADD COLUMN help_text text NULL;
                CREATE TABLE integration_connections (
                    connection_id uuid PRIMARY KEY, tenant_id text NOT NULL,
                    provider_code text NOT NULL DEFAULT 'test-provider',
                    status text NOT NULL DEFAULT 'Active',
                    settings_json jsonb NOT NULL DEFAULT '{}'::jsonb,
                    row_version bigint NOT NULL DEFAULT 1);
                ALTER TABLE workflow_integration_jobs
                    ADD COLUMN connection_version bigint NOT NULL DEFAULT 1;
                CREATE TABLE insurance_connector_adapters (
                    tenant_id text NOT NULL, connection_id uuid NOT NULL,
                    status text NOT NULL, connector_subject text NULL,
                    contract_version text NOT NULL,
                    conformance_suite_version text NOT NULL,
                    certification_expires_at timestamptz NULL,
                    evidence_signature text NULL,
                    evidence_signing_key_id text NULL,
                    certified_connection_version bigint NULL,
                    certified_operations_json jsonb NOT NULL DEFAULT '{}'::jsonb,
                    financial_actions_enabled boolean NOT NULL DEFAULT false,
                    business_approval_reference text NULL);
                INSERT INTO integration_connections (connection_id, tenant_id, settings_json)
                VALUES (@connection, @tenant, '{
                    "workflowOperations": {
                        "enrich": {
                            "responseFieldMappings": {
                                "claimStatus": "claim_status"
                            },
                            "responseParticipantMappings": {
                                "claimant": {
                                    "displayName": "fullName",
                                    "organizationName": "company"
                                }
                            }
                        },
                        "partial-failure": {
                            "responseFieldMappings": {
                                "claimStatus": "claim_status"
                            },
                            "responseParticipantMappings": {
                                "claimant": {
                                    "displayName": "missingName"
                                }
                            }
                        }
                    }
                }'::jsonb);
                INSERT INTO document_type_fields (
                    document_type_id, field_id, field_key, label, field_type, ordinal,
                    is_required, is_searchable, is_sensitive, uniqueness_scope)
                VALUES (@type, @field, 'claim_status', 'Claim status', 'Text', 0,
                    false, true, false, 'None');
                INSERT INTO workflow_document_participants (
                    participant_id, tenant_id, document_id, workflow_instance_id,
                    role_code, role_name, participant_type, display_name,
                    preferred_channel, verification_status, consent_status,
                    source_type, created_by, updated_by)
                VALUES (@participant, @tenant, @document, @instance,
                    'claimant', 'Claimant', 'Person', 'Before mapping',
                    'Email', 'Verified', 'Granted', 'Integration',
                    'integration-user', 'integration-user');
                INSERT INTO workflow_integration_jobs (
                    workflow_integration_job_id, tenant_id, document_id,
                    workflow_instance_id, node_id, connection_id, job_kind,
                    operation_key, request_json, maximum_attempts)
                VALUES (@job, @tenant, @document, @instance, @node, @connection,
                    'IntegrationAction', 'enrich', '{}', 2);
                """))
            {
                arrange.Parameters.AddWithValue("connection", connectionId);
                arrange.Parameters.AddWithValue("participant", participantId);
                arrange.Parameters.AddWithValue("field", fieldId);
                arrange.Parameters.AddWithValue("type", fixture.DocumentTypeId);
                arrange.Parameters.AddWithValue("job", jobId);
                arrange.Parameters.AddWithValue("tenant", fixture.TenantId);
                arrange.Parameters.AddWithValue("document", fixture.DocumentId);
                arrange.Parameters.AddWithValue("instance", fixture.InstanceId);
                arrange.Parameters.AddWithValue("node", Guid.NewGuid());
                await arrange.ExecuteNonQueryAsync();
            }

            var queue = new PostgreSqlWorkflowIntegrationJobQueue(dataSource);
            Assert.Empty(await queue.ClaimForTenantAsync(
                "another-tenant", "authenticated-adapter", "adapter-user",
                5, TimeSpan.FromMinutes(5)));
            var tenantLease = Assert.Single(await queue.ClaimForTenantAsync(
                fixture.TenantId, "authenticated-adapter", "adapter-user",
                5, TimeSpan.FromMinutes(5)));
            Assert.Equal(jobId, tenantLease.WorkflowIntegrationJobId);
            Assert.True(tenantLease.LeaseExpiresAt > DateTimeOffset.UtcNow);
            await queue.CompleteForTenantAsync(fixture.TenantId, jobId,
                "authenticated-adapter","adapter-user",tenantLease.Attempt,true,
                "{\"fullName\":\"Mapped claimant\",\"company\":\"Contoso\",\"claimStatus\":\"Approved\"}",
                null, null);

            await using (var check = dataSource.CreateCommand("""
                SELECT job.status, job.locked_by, participant.display_name,
                       participant.organization_name, participant.row_version,
                       participant.preferred_channel, participant.verification_status,
                       participant.consent_status,
                       (SELECT count(*) FROM workflow_participant_history history
                        WHERE history.tenant_id = @tenant
                          AND history.participant_id = @participant),
                       (SELECT count(*) FROM workflow_search_projection_events projection
                        WHERE projection.tenant_id = @tenant
                          AND projection.event_type = 'ParticipantChanged'
                          AND projection.source_id = @participant),
                        (SELECT count(*) FROM audit_events audit
                         WHERE audit.tenant_id = @tenant
                           AND audit.action = @action
                           AND audit.user_id = 'adapter-user'
                           AND audit.entity_id = CAST(@job AS text)),
                       job.last_error_message,
                       (SELECT value_json #>> '{}'
                        FROM document_metadata_values metadata
                        WHERE metadata.tenant_id = @tenant
                          AND metadata.document_id = job.document_id
                          AND metadata.field_id = @field
                          AND metadata.field_key = 'claim_status'),
                        document.row_version,
                        job.response_json,
                        job.request_json = '{}'::jsonb
                FROM workflow_integration_jobs job
                JOIN workflow_document_participants participant
                  ON participant.tenant_id = job.tenant_id
                 AND participant.participant_id = @participant
                JOIN documents document
                  ON document.tenant_id = job.tenant_id
                 AND document.document_id = job.document_id
                WHERE job.workflow_integration_job_id = @job
                """))
            {
                check.Parameters.AddWithValue("tenant", fixture.TenantId);
                check.Parameters.AddWithValue("participant", participantId);
                check.Parameters.AddWithValue("field", fieldId);
                check.Parameters.AddWithValue("job", jobId);
                check.Parameters.AddWithValue("action", AuditAction.WorkflowIntegrationResponseMapped);
                await using var reader = await check.ExecuteReaderAsync();
                Assert.True(await reader.ReadAsync());
                Assert.True(reader.GetString(0) == "Succeeded",
                    reader.IsDBNull(11) ? reader.GetString(0) : reader.GetString(11));
                Assert.True(reader.IsDBNull(1));
                Assert.Equal("Mapped claimant", reader.GetString(2));
                Assert.Equal("Contoso", reader.GetString(3));
                Assert.Equal(2, reader.GetInt64(4));
                Assert.Equal("Email", reader.GetString(5));
                Assert.Equal("Verified", reader.GetString(6));
                Assert.Equal("Granted", reader.GetString(7));
                Assert.Equal(1, reader.GetInt64(8));
                Assert.Equal(1, reader.GetInt64(9));
                Assert.Equal(1, reader.GetInt64(10));
                Assert.Equal("Approved", reader.GetString(12));
                Assert.Equal(2, reader.GetInt64(13));
                Assert.True(reader.IsDBNull(14));
                Assert.True(reader.GetBoolean(15));
            }

            var partialFailureJobId = Guid.NewGuid();
            await using (var arrangePartialFailure = dataSource.CreateCommand("""
                INSERT INTO workflow_integration_jobs (
                    workflow_integration_job_id, tenant_id, document_id,
                    workflow_instance_id, node_id, connection_id, job_kind,
                    operation_key, request_json, maximum_attempts)
                VALUES (@job, @tenant, @document, @instance, @node, @connection,
                    'IntegrationAction', 'partial-failure', '{}', 2)
                """))
            {
                arrangePartialFailure.Parameters.AddWithValue("job", partialFailureJobId);
                arrangePartialFailure.Parameters.AddWithValue("tenant", fixture.TenantId);
                arrangePartialFailure.Parameters.AddWithValue("document", fixture.DocumentId);
                arrangePartialFailure.Parameters.AddWithValue("instance", fixture.InstanceId);
                arrangePartialFailure.Parameters.AddWithValue("node", Guid.NewGuid());
                arrangePartialFailure.Parameters.AddWithValue("connection", connectionId);
                await arrangePartialFailure.ExecuteNonQueryAsync();
            }
            var partialFailureLease=Assert.Single(await queue.ClaimForTenantAsync(
                fixture.TenantId, "atomic-adapter", "adapter-user", 5,
                TimeSpan.FromMinutes(5)));
            Assert.Equal(partialFailureJobId,partialFailureLease.WorkflowIntegrationJobId);
            await queue.CompleteForTenantAsync(fixture.TenantId, partialFailureJobId,
                "atomic-adapter","adapter-user",partialFailureLease.Attempt,true,
                "{\"claimStatus\":\"Must roll back\"}", null, null);
            await using (var atomicCheck = dataSource.CreateCommand("""
                SELECT job.status, job.last_error_code,
                       metadata.value_json #>> '{}', document.row_version,
                       participant.display_name
                FROM workflow_integration_jobs job
                JOIN documents document ON document.tenant_id = job.tenant_id
                    AND document.document_id = job.document_id
                JOIN document_metadata_values metadata ON metadata.tenant_id = job.tenant_id
                    AND metadata.document_id = job.document_id AND metadata.field_id = @field
                JOIN workflow_document_participants participant ON participant.tenant_id = job.tenant_id
                    AND participant.participant_id = @participant
                WHERE job.workflow_integration_job_id = @job
                """))
            {
                atomicCheck.Parameters.AddWithValue("job", partialFailureJobId);
                atomicCheck.Parameters.AddWithValue("field", fieldId);
                atomicCheck.Parameters.AddWithValue("participant", participantId);
                await using var reader = await atomicCheck.ExecuteReaderAsync();
                Assert.True(await reader.ReadAsync());
                Assert.Equal("RetryScheduled", reader.GetString(0));
                Assert.Equal("IntegrationResponseMappingInvalid", reader.GetString(1));
                Assert.Equal("Approved", reader.GetString(2));
                Assert.Equal(2, reader.GetInt64(3));
                Assert.Equal("Mapped claimant", reader.GetString(4));
            }

            var missingResponseJobId = Guid.NewGuid();
            await using (var arrangeMissing = dataSource.CreateCommand("""
                INSERT INTO workflow_integration_jobs (
                    workflow_integration_job_id, tenant_id, document_id,
                    workflow_instance_id, node_id, connection_id, job_kind,
                    operation_key, request_json, maximum_attempts)
                VALUES (@job, @tenant, @document, @instance, @node, @connection,
                    'WebhookApiCall', 'enrich', '{}', 2)
                """))
            {
                arrangeMissing.Parameters.AddWithValue("job", missingResponseJobId);
                arrangeMissing.Parameters.AddWithValue("tenant", fixture.TenantId);
                arrangeMissing.Parameters.AddWithValue("document", fixture.DocumentId);
                arrangeMissing.Parameters.AddWithValue("instance", fixture.InstanceId);
                arrangeMissing.Parameters.AddWithValue("node", Guid.NewGuid());
                arrangeMissing.Parameters.AddWithValue("connection", connectionId);
                await arrangeMissing.ExecuteNonQueryAsync();
            }
            var missingResponseLease=Assert.Single(await queue.ClaimForTenantAsync(
                fixture.TenantId, "authenticated-adapter", "adapter-user", 5,
                TimeSpan.FromMinutes(5)));
            Assert.Equal(missingResponseJobId,missingResponseLease.WorkflowIntegrationJobId);
            await queue.CompleteForTenantAsync(fixture.TenantId, missingResponseJobId,
                "authenticated-adapter","adapter-user",missingResponseLease.Attempt,true,
                null, null, null);
            await using var failure = dataSource.CreateCommand("""
                SELECT status, last_error_code, response_json, locked_by
                FROM workflow_integration_jobs WHERE workflow_integration_job_id = @job
                """);
            failure.Parameters.AddWithValue("job", missingResponseJobId);
            await using var failureReader = await failure.ExecuteReaderAsync();
            Assert.True(await failureReader.ReadAsync());
            Assert.Equal("RetryScheduled", failureReader.GetString(0));
            Assert.Equal("IntegrationResponseMappingInvalid", failureReader.GetString(1));
            Assert.True(failureReader.IsDBNull(2));
            Assert.True(failureReader.IsDBNull(3));
            await failureReader.DisposeAsync();

            var callbackJobId = Guid.NewGuid();
            await using (var arrangeCallback = dataSource.CreateCommand("""
                INSERT INTO workflow_integration_jobs (
                    workflow_integration_job_id, tenant_id, document_id,
                    workflow_instance_id, node_id, connection_id, job_kind,
                    operation_key, request_json, maximum_attempts)
                VALUES (@job, @tenant, @document, @instance, @node, @connection,
                    'WebhookApiCall', 'enrich', '{}', 3)
                """))
            {
                arrangeCallback.Parameters.AddWithValue("job", callbackJobId);
                arrangeCallback.Parameters.AddWithValue("tenant", fixture.TenantId);
                arrangeCallback.Parameters.AddWithValue("document", fixture.DocumentId);
                arrangeCallback.Parameters.AddWithValue("instance", fixture.InstanceId);
                arrangeCallback.Parameters.AddWithValue("node", Guid.NewGuid());
                arrangeCallback.Parameters.AddWithValue("connection", connectionId);
                await arrangeCallback.ExecuteNonQueryAsync();
            }
            var callbackLease=Assert.Single(await queue.ClaimForTenantAsync(
                fixture.TenantId, "callback-adapter", "adapter-user", 5,
                TimeSpan.FromMinutes(5)));
            Assert.Equal(callbackJobId,callbackLease.WorkflowIntegrationJobId);
            var registration = await queue.AwaitCallbackForTenantAsync(
                fixture.TenantId,callbackJobId,"callback-adapter","adapter-user",callbackLease.Attempt,
                DateTimeOffset.UtcNow.AddHours(1));
            Assert.True(await queue.CompleteCallbackAsync(registration.CapabilityToken, true,
                "{\"fullName\":\"Callback claimant\",\"company\":\"Fabrikam\",\"claimStatus\":\"Closed\"}",
                null, null));
            Assert.False(await queue.CompleteCallbackAsync(registration.CapabilityToken, true,
                "{}", null, null));
            await using var callbackCheck = dataSource.CreateCommand("""
                SELECT status, callback_capability_hash, locked_by,
                    (SELECT count(*) FROM audit_events
                     WHERE tenant_id = @tenant AND entity_id = CAST(@job AS text)
                       AND action = @callback_action),
                    (SELECT count(*) FROM audit_events
                     WHERE tenant_id = @tenant AND entity_id = CAST(@job AS text)
                       AND action = @success_action)
                FROM workflow_integration_jobs
                WHERE workflow_integration_job_id = @job
                """);
            callbackCheck.Parameters.AddWithValue("tenant", fixture.TenantId);
            callbackCheck.Parameters.AddWithValue("job", callbackJobId);
            callbackCheck.Parameters.AddWithValue("callback_action",
                AuditAction.WorkflowIntegrationCallbackCompleted);
            callbackCheck.Parameters.AddWithValue("success_action",
                AuditAction.WorkflowIntegrationSucceeded);
            await using var callbackReader = await callbackCheck.ExecuteReaderAsync();
            Assert.True(await callbackReader.ReadAsync());
            Assert.Equal("Succeeded", callbackReader.GetString(0));
            Assert.True(callbackReader.IsDBNull(1));
            Assert.True(callbackReader.IsDBNull(2));
            Assert.Equal(1, callbackReader.GetInt64(3));
            Assert.Equal(1, callbackReader.GetInt64(4));
        }
        finally
        {
            await using var drop = admin.CreateCommand($"DROP SCHEMA \"{schema}\" CASCADE");
            await drop.ExecuteNonQueryAsync();
        }
    }

    [Fact]
    public async Task Generation_queue_leases_retries_and_completes_durably()
    {
        var connectionString = Environment.GetEnvironmentVariable("CONTENTVERSE_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connectionString)) return;
        var schema = $"generation_queue_{Guid.NewGuid():N}";
        await using var admin = NpgsqlDataSource.Create(connectionString);
        await using (var create = admin.CreateCommand($"CREATE SCHEMA \"{schema}\""))
            await create.ExecuteNonQueryAsync();
        try
        {
            var scopedConnection = new NpgsqlConnectionStringBuilder(connectionString)
            {
                SearchPath = schema
            }.ConnectionString;
            await using var dataSource = NpgsqlDataSource.Create(scopedConnection);
            await CreateFoundationAsync(dataSource);
            await ApplyMigrationAsync(dataSource);
            var fixture = await SeedAsync(dataSource);
            var templateId = Guid.NewGuid();
            var nodeId = Guid.NewGuid();
            var jobId = Guid.NewGuid();
            await using (var arrange = dataSource.CreateCommand("""
                CREATE TABLE storage_objects (
                    object_id uuid PRIMARY KEY, tenant_id text NOT NULL,
                    storage_id text NOT NULL, object_key text NOT NULL,
                    encryption_key_id text NOT NULL, status text NOT NULL,
                    plaintext_size_bytes bigint NOT NULL, plaintext_sha256 text NOT NULL);
                CREATE TABLE form_templates (
                    template_id uuid PRIMARY KEY, tenant_id text NOT NULL,
                    definition_json jsonb NOT NULL, definition_hash text NOT NULL,
                    pdf_template_object_id uuid NULL, pdf_original_file_name text NULL);
                INSERT INTO form_templates (
                    template_id, tenant_id, definition_json, definition_hash)
                VALUES (@template, @tenant,
                    '{"fields":[{"key":"claim_number","type":"Text"}]}'::jsonb,
                    repeat('d', 64));
                INSERT INTO document_metadata_values (
                    tenant_id, document_id, field_key, value_json)
                VALUES (@tenant, @document, 'claim_number', '"CLM-42"'::jsonb);
                INSERT INTO workflow_generation_jobs (
                    workflow_generation_job_id, tenant_id, document_id,
                    workflow_instance_id, node_id, template_id, output_name,
                    destination_json, maximum_attempts)
                VALUES (@job, @tenant, @document, @instance, @node, @template,
                    'claim-package.pdf', '{"mode":"DocumentContent"}'::jsonb, 2);
                """))
            {
                arrange.Parameters.AddWithValue("template", templateId);
                arrange.Parameters.AddWithValue("tenant", fixture.TenantId);
                arrange.Parameters.AddWithValue("document", fixture.DocumentId);
                arrange.Parameters.AddWithValue("instance", fixture.InstanceId);
                arrange.Parameters.AddWithValue("node", nodeId);
                arrange.Parameters.AddWithValue("job", jobId);
                await arrange.ExecuteNonQueryAsync();
            }

            var queue = new PostgreSqlWorkflowGenerationJobQueue(dataSource);
            var first = Assert.Single(await queue.ClaimAsync(
                "generation-test", 5, TimeSpan.FromMinutes(5)));
            Assert.Equal(jobId, first.WorkflowGenerationJobId);
            Assert.Equal("claim-package.pdf", first.OutputName);
            Assert.Contains("CLM-42", first.AnswersJson, StringComparison.Ordinal);
            Assert.Equal(1, first.Attempt);
            await queue.FailAsync(
                fixture.TenantId, jobId, "generation-test", first.Attempt,
                "TransientRenderFailure");

            await using (var due = dataSource.CreateCommand("""
                UPDATE workflow_generation_jobs SET available_at = now() - interval '1 second'
                WHERE workflow_generation_job_id = @job
                """))
            {
                due.Parameters.AddWithValue("job", jobId);
                await due.ExecuteNonQueryAsync();
            }
            var second = Assert.Single(await queue.ClaimAsync(
                "generation-test", 5, TimeSpan.FromMinutes(5)));
            Assert.Equal(2, second.Attempt);
            var generatedItemVersionId = Guid.NewGuid();
            await using (var generated = dataSource.CreateCommand("""
                INSERT INTO document_content_items (content_item_id, tenant_id, document_id)
                VALUES (@content_item, @tenant, @document);
                INSERT INTO document_content_item_versions (
                    item_version_id, tenant_id, document_id, content_item_id,
                    artifact_id, name, media_type, size_bytes, plaintext_sha256)
                VALUES (@item_version, @tenant, @document, @content_item,
                    @artifact, 'claim-package.pdf', 'application/pdf', 2048,
                    repeat('e', 64));
                """))
            {
                generated.Parameters.AddWithValue("content_item", jobId);
                generated.Parameters.AddWithValue("item_version", generatedItemVersionId);
                generated.Parameters.AddWithValue("artifact", Guid.NewGuid());
                generated.Parameters.AddWithValue("tenant", fixture.TenantId);
                generated.Parameters.AddWithValue("document", fixture.DocumentId);
                await generated.ExecuteNonQueryAsync();
            }
            await queue.CompleteAsync(
                fixture.TenantId, jobId, "generation-test", second.Attempt, jobId,
                generatedItemVersionId);

            await using var check = dataSource.CreateCommand("""
                SELECT status, attempt_count, generated_content_item_id,
                       generated_item_version_id, locked_by,
                       completed_at IS NOT NULL
                FROM workflow_generation_jobs WHERE workflow_generation_job_id = @job
                """);
            check.Parameters.AddWithValue("job", jobId);
            await using var reader = await check.ExecuteReaderAsync();
            Assert.True(await reader.ReadAsync());
            Assert.Equal("Succeeded", reader.GetString(0));
            Assert.Equal(2, reader.GetInt32(1));
            Assert.Equal(jobId, reader.GetGuid(2));
            Assert.Equal(generatedItemVersionId, reader.GetGuid(3));
            Assert.True(reader.IsDBNull(4));
            Assert.True(reader.GetBoolean(5));
            await reader.DisposeAsync();

            await using (var terminal = dataSource.CreateCommand("""
                UPDATE workflow_generation_jobs SET status = 'NeedsResolution'
                WHERE workflow_generation_job_id = @job
                """))
            {
                terminal.Parameters.AddWithValue("job", jobId);
                await terminal.ExecuteNonQueryAsync();
            }
            var unified = new PostgreSqlUnifiedDocumentWorkflowRepository(
                dataSource, new TestCapabilityProtector());
            var health = await unified.GetAutomationHealthAsync(fixture.TenantId);
            Assert.Equal(1, health.GenerationNeedsResolutionCount);
            var repaired = await unified.RepairAutomationJobAsync(new(
                fixture.TenantId, WorkflowAutomationJobKind.Generation, jobId,
                "Template storage recovered", "integration-admin"));
            Assert.NotNull(repaired);
            Assert.Equal("Pending", repaired!.Status);
            await using (var recoveryAudit = dataSource.CreateCommand("""
                SELECT user_id, metadata_json ->> 'jobKind', metadata_json ->> 'reason'
                FROM audit_events
                WHERE tenant_id = @tenant
                  AND action = 'workflow.automation_job_requeued'
                  AND entity_id = @job
                """))
            {
                recoveryAudit.Parameters.AddWithValue("tenant", fixture.TenantId);
                recoveryAudit.Parameters.AddWithValue("job", jobId.ToString());
                await using var recoveryReader = await recoveryAudit.ExecuteReaderAsync();
                Assert.True(await recoveryReader.ReadAsync());
                Assert.Equal("integration-admin", recoveryReader.GetString(0));
                Assert.Equal("Generation", recoveryReader.GetString(1));
                Assert.Equal("Template storage recovered", recoveryReader.GetString(2));
            }
            var recovered = Assert.Single(await queue.ClaimAsync(
                "generation-test", 5, TimeSpan.FromMinutes(5)));
            Assert.Equal(1, recovered.Attempt);
        }
        finally
        {
            await using var drop = admin.CreateCommand($"DROP SCHEMA \"{schema}\" CASCADE");
            await drop.ExecuteNonQueryAsync();
        }
    }

    [Fact]
    public async Task Runtime_external_request_pauses_and_resumes_from_completed_capability()
    {
        var connectionString = Environment.GetEnvironmentVariable("CONTENTVERSE_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connectionString)) return;
        var schema = $"external_gate_{Guid.NewGuid():N}";
        await using var admin = NpgsqlDataSource.Create(connectionString);
        await using (var create = admin.CreateCommand($"CREATE SCHEMA \"{schema}\""))
            await create.ExecuteNonQueryAsync();
        try
        {
            var scopedConnection = new NpgsqlConnectionStringBuilder(connectionString)
            {
                SearchPath = schema
            }.ConnectionString;
            await using var dataSource = NpgsqlDataSource.Create(scopedConnection);
            await CreateFoundationAsync(dataSource);
            await ApplyMigrationAsync(dataSource);
            var fixture = await SeedAsync(dataSource);
            var documentId = Guid.NewGuid();
            var participantId = Guid.NewGuid();
            var startId = Guid.NewGuid();
            var resolveId = Guid.NewGuid();
            var updateId = Guid.NewGuid();
            var evidenceId = Guid.NewGuid();
            var requestId = Guid.NewGuid();
            var validateId = Guid.NewGuid();
            var timerId = Guid.NewGuid();
            var graph = new WorkflowGraphDefinition(
                [
                    new(startId, "start", "Start", WorkflowNodeType.Start, 0, 0,
                        new Dictionary<string, string>()),
                    new(resolveId, "resolve-claimant", "Resolve claimant",
                        WorkflowNodeType.ResolveParticipant, 50, 0,
                        new Dictionary<string, string>
                        {
                            ["participantRoleCode"] = "claimant",
                            ["resolutionSource"] = "Api"
                        }),
                    new(updateId, "update-claimant", "Update claimant",
                        WorkflowNodeType.UpdateParticipant, 75, 0,
                        new Dictionary<string, string>
                        {
                            ["participantRoleCode"] = "claimant",
                            ["mappingJson"] =
                                "{\"displayName\":\"metadata.claimant_name\",\"preferredChannel\":\"literal:Email\"}"
                        }),
                    new(evidenceId, "damage-evidence", "Require damage evidence",
                        WorkflowNodeType.EvidenceRequirement, 90, 0,
                        new Dictionary<string, string>
                        {
                            ["requirementCode"] = "damage_photos",
                            ["requirementLabel"] = "Damage photos",
                            ["minimumFileCount"] = "1",
                            ["maximumFileCount"] = "2"
                        }),
                    new(requestId, "claimant-request", "Request claimant information",
                        WorkflowNodeType.ExternalRequest, 100, 0,
                        new Dictionary<string, string>
                        {
                            ["participantRoleCode"] = "claimant",
                            ["requestTemplateKey"] = "claimant-information",
                            ["requestKind"] = "Information",
                            ["informationFieldsJson"] = """{"fields":[{"key":"name","label":"Your name","type":"Text","required":true,"maximumLength":160,"targetFieldKey":"claimant_name"}]}""",
                            ["capabilityLifetime"] = "P7D",
                            ["dueDuration"] = "P5D",
                            ["maximumReminders"] = "2",
                            ["reminderInterval"] = "P2D"
                        }),
                    new(validateId, "validate-damage", "Validate damage evidence",
                        WorkflowNodeType.ValidateEvidence, 150, 0,
                        new Dictionary<string, string>
                        {
                            ["requirementCode"] = "damage_photos",
                            ["validationPolicyKey"] = "claims-standard"
                        }),
                    new(timerId, "after-response", "After response", WorkflowNodeType.Timer,
                        200, 0, new Dictionary<string, string> { ["duration"] = "P1D" })
                ],
                [
                    new(Guid.NewGuid(), startId, resolveId, null, null),
                    new(Guid.NewGuid(), resolveId, updateId, null, null),
                    new(Guid.NewGuid(), updateId, evidenceId, null, null),
                    new(Guid.NewGuid(), evidenceId, requestId, null, null),
                    new(Guid.NewGuid(), requestId, validateId, "Completed", "Completed"),
                    new(Guid.NewGuid(), validateId, timerId, "Accepted", "Accepted")
                ]);
            var jsonOptions = new JsonSerializerOptions(JsonSerializerDefaults.Web);
            jsonOptions.Converters.Add(new JsonStringEnumConverter());
            await using (var seed = dataSource.CreateCommand("""
                UPDATE workflow_versions SET graph_json = @graph
                WHERE workflow_id = @workflow AND version_number = 1;
                INSERT INTO document_type_workflow_assignments (
                    document_type_id, workflow_id, workflow_version_number, assigned_by)
                VALUES (@type, @workflow, 1, 'integration-user');
                INSERT INTO documents (
                    document_id, tenant_id, room_id, name, status, content_type, size_bytes,
                    created_by, document_type_id, document_type_code, document_type_name,
                    document_type_row_version, selected_workflow_id,
                    selected_workflow_version_number)
                VALUES (@document, @tenant, @room, 'External gate claim', 'Active',
                    'application/pdf', 0, 'integration-user', @type, 'runtime-type',
                    'Runtime type', 1, @workflow, 1);
                INSERT INTO workflow_document_participants (
                    participant_id, tenant_id, document_id, role_code, role_name,
                    participant_type, display_name, preferred_channel, verification_status,
                    consent_status, source_type, created_by, updated_by)
                VALUES (@participant, @tenant, @document, 'claimant', 'Claimant',
                    'Person', 'Runtime Claimant', 'Email', 'Verified', 'Granted', 'Api',
                    'integration-user', 'integration-user');
                INSERT INTO workflow_participant_contact_points (
                    contact_point_id, tenant_id, participant_id, channel, normalized_value,
                    value_hash, is_primary, verification_status, verified_at)
                VALUES (gen_random_uuid(), @tenant, @participant, 'Email',
                    'runtime.claimant@example.com', repeat('a', 64), true, 'Verified', now());
                INSERT INTO document_metadata_values (tenant_id, document_id, field_key, value_json)
                VALUES (@tenant, @document, 'claimant_name', '"Updated Claimant"'::jsonb);
                """))
            {
                seed.Parameters.AddWithValue("graph", NpgsqlDbType.Jsonb,
                    JsonSerializer.Serialize(graph, jsonOptions));
                seed.Parameters.AddWithValue("workflow", fixture.WorkflowId);
                seed.Parameters.AddWithValue("type", fixture.DocumentTypeId);
                seed.Parameters.AddWithValue("document", documentId);
                seed.Parameters.AddWithValue("tenant", fixture.TenantId);
                seed.Parameters.AddWithValue("room", fixture.RoomId);
                seed.Parameters.AddWithValue("participant", participantId);
                await seed.ExecuteNonQueryAsync();
            }

            var protector = new TestCapabilityProtector();
            var runtime = new PostgreSqlWorkflowRuntimeRepository(dataSource, protector);
            var started = await runtime.StartForDocumentAsync(new(
                fixture.TenantId, fixture.RoomId, documentId, "External gate claim",
                fixture.DocumentTypeId, "integration-user", WorkflowStartSource.DocumentCreated));
            Assert.NotNull(started);
            Assert.Equal(requestId, started!.CurrentNodeId);
            await using (var resolvedParticipant = dataSource.CreateCommand("""
                SELECT workflow_instance_id, display_name, row_version
                FROM workflow_document_participants
                WHERE tenant_id = @tenant AND participant_id = @participant
                """))
            {
                resolvedParticipant.Parameters.AddWithValue("tenant", fixture.TenantId);
                resolvedParticipant.Parameters.AddWithValue("participant", participantId);
                await using var reader = await resolvedParticipant.ExecuteReaderAsync();
                Assert.True(await reader.ReadAsync());
                Assert.Equal(started.WorkflowInstanceId, reader.GetGuid(0));
                Assert.Equal("Updated Claimant", reader.GetString(1));
                Assert.Equal(3, reader.GetInt64(2));
            }

            Guid externalRequestId;
            string capability;
            await using (var request = dataSource.CreateCommand("""
                SELECT external_request_id, capability_hash, protected_capability
                FROM workflow_external_requests
                WHERE tenant_id = @tenant AND workflow_instance_id = @instance
                """))
            {
                request.Parameters.AddWithValue("tenant", fixture.TenantId);
                request.Parameters.AddWithValue("instance", started.WorkflowInstanceId);
                await using var reader = await request.ExecuteReaderAsync();
                Assert.True(await reader.ReadAsync());
                externalRequestId = reader.GetGuid(0);
                capability = protector.Unprotect(fixture.TenantId, externalRequestId,
                    reader.GetString(2));
                Assert.Equal(WorkflowExternalCapability.Hash(capability), reader.GetString(1));
            }
            await using (var paused = dataSource.CreateCommand("""
                SELECT action_type, status FROM workflow_scheduled_actions
                WHERE tenant_id = @tenant AND workflow_instance_id = @instance AND node_id = @node
                """))
            {
                paused.Parameters.AddWithValue("tenant", fixture.TenantId);
                paused.Parameters.AddWithValue("instance", started.WorkflowInstanceId);
                paused.Parameters.AddWithValue("node", requestId);
                await using var reader = await paused.ExecuteReaderAsync();
                Assert.True(await reader.ReadAsync());
                Assert.Equal("ExternalRequestGate", reader.GetString(0));
                Assert.Equal("Pending", reader.GetString(1));
            }

            var unified = new PostgreSqlUnifiedDocumentWorkflowRepository(dataSource, protector);
            Assert.Equal(WorkflowExternalRequestState.Completed,
                (await unified.CompleteExternalRequestAsync(new(capability, "runtime-submission", new Dictionary<string,string?>{{"name","Updated Claimant"}})))!.State);
            await using (var due = dataSource.CreateCommand("""
                UPDATE workflow_evidence_requirements SET state = 'Received'
                WHERE tenant_id = @tenant AND workflow_instance_id = @instance
                  AND requirement_code = 'damage_photos';
                UPDATE workflow_scheduled_actions SET due_at = now() - interval '1 second'
                WHERE tenant_id = @tenant AND workflow_instance_id = @instance AND node_id = @node
                """))
            {
                due.Parameters.AddWithValue("tenant", fixture.TenantId);
                due.Parameters.AddWithValue("instance", started.WorkflowInstanceId);
                due.Parameters.AddWithValue("node", requestId);
                await due.ExecuteNonQueryAsync();
            }
            var processed = await runtime.ProcessDueActionsAsync("external-gate-worker", 10);
            Assert.Equal(1, processed.Completed);
            await using (var validationPaused = dataSource.CreateCommand("""
                SELECT i.current_node_id, a.action_type, e.state
                FROM workflow_instances i
                JOIN workflow_scheduled_actions a
                  ON a.tenant_id = i.tenant_id AND a.workflow_instance_id = i.workflow_instance_id
                 AND a.node_id = @validation AND a.status = 'Pending'
                JOIN workflow_evidence_requirements e
                  ON e.tenant_id = i.tenant_id AND e.workflow_instance_id = i.workflow_instance_id
                 AND e.requirement_code = 'damage_photos'
                WHERE i.tenant_id = @tenant AND i.workflow_instance_id = @instance
                """))
            {
                validationPaused.Parameters.AddWithValue("tenant", fixture.TenantId);
                validationPaused.Parameters.AddWithValue("instance", started.WorkflowInstanceId);
                validationPaused.Parameters.AddWithValue("validation", validateId);
                await using var reader = await validationPaused.ExecuteReaderAsync();
                Assert.True(await reader.ReadAsync());
                Assert.Equal(validateId, reader.GetGuid(0));
                Assert.Equal("EvidenceValidationGate", reader.GetString(1));
                Assert.Equal("AutomatedChecks", reader.GetString(2));
            }
            await using (var accept = dataSource.CreateCommand("""
                UPDATE workflow_evidence_requirements SET state = 'Accepted', row_version = row_version + 1
                WHERE tenant_id = @tenant AND workflow_instance_id = @instance
                  AND requirement_code = 'damage_photos';
                UPDATE workflow_scheduled_actions SET due_at = now() - interval '1 second'
                WHERE tenant_id = @tenant AND workflow_instance_id = @instance AND node_id = @validation;
                """))
            {
                accept.Parameters.AddWithValue("tenant", fixture.TenantId);
                accept.Parameters.AddWithValue("instance", started.WorkflowInstanceId);
                accept.Parameters.AddWithValue("validation", validateId);
                await accept.ExecuteNonQueryAsync();
            }
            processed = await runtime.ProcessDueActionsAsync("evidence-gate-worker", 10);
            Assert.Equal(1, processed.Completed);
            await using (var resumed = dataSource.CreateCommand("""
                SELECT current_node_id FROM workflow_instances
                WHERE tenant_id = @tenant AND workflow_instance_id = @instance
                """))
            {
                resumed.Parameters.AddWithValue("tenant", fixture.TenantId);
                resumed.Parameters.AddWithValue("instance", started.WorkflowInstanceId);
                Assert.Equal(timerId, (Guid?)await resumed.ExecuteScalarAsync());
            }
            await using var transition = dataSource.CreateCommand("""
                SELECT count(*) FROM workflow_transition_history
                WHERE tenant_id = @tenant AND workflow_instance_id = @instance
                  AND ((source_node_id = @request AND target_node_id = @validation
                        AND outcome = 'Completed')
                    OR (source_node_id = @validation AND target_node_id = @timer
                        AND outcome = 'Accepted'))
                """);
            transition.Parameters.AddWithValue("tenant", fixture.TenantId);
            transition.Parameters.AddWithValue("instance", started.WorkflowInstanceId);
            transition.Parameters.AddWithValue("request", requestId);
            transition.Parameters.AddWithValue("validation", validateId);
            transition.Parameters.AddWithValue("timer", timerId);
            Assert.Equal(2L, (long)(await transition.ExecuteScalarAsync() ?? 0L));

            var correctionDocumentId = Guid.NewGuid();
            var correctionParticipantId = Guid.NewGuid();
            var correctionStartId = Guid.NewGuid();
            var correctionEvidenceId = Guid.NewGuid();
            var correctionRequestId = Guid.NewGuid();
            var correctionEndId = Guid.NewGuid();
            var correctionGraph = new WorkflowGraphDefinition(
                [
                    new(correctionStartId, "start", "Start", WorkflowNodeType.Start, 0, 0,
                        new Dictionary<string, string>()),
                    new(correctionEvidenceId, "invoice-evidence", "Require invoice",
                        WorkflowNodeType.EvidenceRequirement, 50, 0,
                        new Dictionary<string, string>
                        {
                            ["requirementCode"] = "repair_invoice",
                            ["requirementLabel"] = "Repair invoice",
                            ["participantRoleCode"] = "claimant",
                            ["minimumFileCount"] = "1", ["maximumFileCount"] = "2"
                        }),
                    new(correctionRequestId, "correct-invoice", "Correct invoice",
                        WorkflowNodeType.RequestCorrection, 100, 0,
                        new Dictionary<string, string>
                        {
                            ["requirementCode"] = "repair_invoice",
                            ["participantRoleCode"] = "claimant",
                            ["correctionTemplateKey"] = "repair-invoice-correction",
                            ["maximumCorrectionRounds"] = "2",
                            ["capabilityLifetime"] = "P7D"
                        }),
                    new(correctionEndId, "end", "End", WorkflowNodeType.Timer, 150, 0,
                        new Dictionary<string, string> { ["duration"] = "P1D" })
                ],
                [
                    new(Guid.NewGuid(), correctionStartId, correctionEvidenceId, null, null),
                    new(Guid.NewGuid(), correctionEvidenceId, correctionRequestId, null, null),
                    new(Guid.NewGuid(), correctionRequestId, correctionEndId, "Completed", "Completed")
                ]);
            await using (var seedCorrection = dataSource.CreateCommand("""
                UPDATE workflow_versions SET graph_json = @graph
                WHERE workflow_id = @workflow AND version_number = 1;
                INSERT INTO documents (
                    document_id, tenant_id, room_id, name, status, content_type, size_bytes,
                    created_by, document_type_id, document_type_code, document_type_name,
                    document_type_row_version, selected_workflow_id,
                    selected_workflow_version_number)
                VALUES (@document, @tenant, @room, 'Correction claim', 'Active',
                    'application/pdf', 0, 'integration-user', @type, 'runtime-type',
                    'Runtime type', 1, @workflow, 1);
                INSERT INTO workflow_document_participants (
                    participant_id, tenant_id, document_id, role_code, role_name,
                    participant_type, display_name, preferred_channel, verification_status,
                    consent_status, source_type, created_by, updated_by)
                VALUES (@participant, @tenant, @document, 'claimant', 'Claimant',
                    'Person', 'Correction Claimant', 'Email', 'Verified', 'Granted', 'Api',
                    'integration-user', 'integration-user');
                INSERT INTO workflow_participant_contact_points (
                    contact_point_id, tenant_id, participant_id, channel, normalized_value,
                    value_hash, is_primary, verification_status, verified_at)
                VALUES (gen_random_uuid(), @tenant, @participant, 'Email',
                    'correction.claimant@example.com', repeat('b', 64), true, 'Verified', now());
                """))
            {
                seedCorrection.Parameters.AddWithValue("graph", NpgsqlDbType.Jsonb,
                    JsonSerializer.Serialize(correctionGraph, jsonOptions));
                seedCorrection.Parameters.AddWithValue("workflow", fixture.WorkflowId);
                seedCorrection.Parameters.AddWithValue("type", fixture.DocumentTypeId);
                seedCorrection.Parameters.AddWithValue("document", correctionDocumentId);
                seedCorrection.Parameters.AddWithValue("tenant", fixture.TenantId);
                seedCorrection.Parameters.AddWithValue("room", fixture.RoomId);
                seedCorrection.Parameters.AddWithValue("participant", correctionParticipantId);
                await seedCorrection.ExecuteNonQueryAsync();
            }
            var correctionStarted = await runtime.StartForDocumentAsync(new(
                fixture.TenantId, fixture.RoomId, correctionDocumentId, "Correction claim",
                fixture.DocumentTypeId, "integration-user", WorkflowStartSource.DocumentCreated));
            Assert.NotNull(correctionStarted);
            Assert.Equal(correctionRequestId, correctionStarted!.CurrentNodeId);
            await using var correctionCheck = dataSource.CreateCommand("""
                SELECT request.request_kind, request.correction_round,
                       evidence.state, request.maximum_correction_rounds
                FROM workflow_external_requests request
                JOIN workflow_evidence_requirements evidence
                  ON evidence.tenant_id = request.tenant_id
                 AND evidence.evidence_requirement_id = request.evidence_requirement_id
                WHERE request.tenant_id = @tenant
                  AND request.workflow_instance_id = @instance
                  AND request.node_id = @node
                """);
            correctionCheck.Parameters.AddWithValue("tenant", fixture.TenantId);
            correctionCheck.Parameters.AddWithValue("instance", correctionStarted.WorkflowInstanceId);
            correctionCheck.Parameters.AddWithValue("node", correctionRequestId);
            await using var correctionReader = await correctionCheck.ExecuteReaderAsync();
            Assert.True(await correctionReader.ReadAsync());
            Assert.Equal("Correction", correctionReader.GetString(0));
            Assert.Equal(1, correctionReader.GetInt32(1));
            Assert.Equal("CorrectionRequested", correctionReader.GetString(2));
            Assert.Equal(2, correctionReader.GetInt32(3));
        }
        finally
        {
            await using var drop = admin.CreateCommand($"DROP SCHEMA \"{schema}\" CASCADE");
            await drop.ExecuteNonQueryAsync();
        }
    }

    [Fact]
    public async Task Participant_and_evidence_mutations_are_tenant_isolated_concurrent_audited_and_projected()
    {
        var connectionString = Environment.GetEnvironmentVariable("CONTENTVERSE_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connectionString)) return;
        var schema = $"unified_workflow_{Guid.NewGuid():N}";
        await using var admin = NpgsqlDataSource.Create(connectionString);
        await using (var create = admin.CreateCommand($"CREATE SCHEMA \"{schema}\""))
            await create.ExecuteNonQueryAsync();
        try
        {
            var scopedConnection = new NpgsqlConnectionStringBuilder(connectionString)
            {
                SearchPath = schema
            }.ConnectionString;
            await using var dataSource = NpgsqlDataSource.Create(scopedConnection);
            await CreateFoundationAsync(dataSource);
            await ApplyMigrationAsync(dataSource);
            var fixture = await SeedAsync(dataSource);
            var capabilityProtector = new TestCapabilityProtector();
            var repository = new PostgreSqlUnifiedDocumentWorkflowRepository(
                dataSource, capabilityProtector);

            var participant = await repository.SaveParticipantAsync(new(
                null, fixture.TenantId, fixture.DocumentId, fixture.InstanceId,
                "claimant", "Claimant", WorkflowParticipantType.Person, "John Smith", null,
                WorkflowCommunicationChannel.Email, "en-US", "America/Chicago",
                WorkflowParticipantVerificationStatus.Verified,
                WorkflowParticipantConsentStatus.Granted, new Dictionary<string, string>(),
                WorkflowParticipantSource.Api, "claim-api-1",
                [new(null, WorkflowCommunicationChannel.Email, "Primary",
                    "CLAIMANT@EXAMPLE.COM", true, WorkflowParticipantVerificationStatus.Verified),
                 new(null, WorkflowCommunicationChannel.Sms, "Mobile",
                    "+1 (312) 555-0199", true, WorkflowParticipantVerificationStatus.Verified)],
                null, "integration-user", fixture.NodeId));

            Assert.Contains(participant.ContactPoints,
                point => point.NormalizedValue == "claimant@example.com");
            Assert.Null(await repository.FindForDocumentAsync(fixture.OtherTenantId, fixture.DocumentId));
            var work = await repository.FindForDocumentAsync(fixture.TenantId, fixture.DocumentId);
            Assert.NotNull(work);
            Assert.Single(work!.Participants);

            var stale = new SaveWorkflowParticipantCommand(
                participant.ParticipantId, fixture.TenantId, fixture.DocumentId, fixture.InstanceId,
                participant.RoleCode, participant.RoleName, participant.ParticipantType,
                participant.DisplayName, participant.OrganizationName, participant.PreferredChannel,
                participant.LanguageCode, participant.TimeZoneId, participant.VerificationStatus,
                participant.ConsentStatus, participant.CommunicationRestrictions,
                participant.Source, participant.SourceReference,
                participant.ContactPoints.Select(point => new SaveWorkflowParticipantContactPoint(
                    point.ContactPointId, point.Channel, point.Label, point.NormalizedValue,
                    point.IsPrimary, point.VerificationStatus, point.RowVersion)).ToArray(),
                0, "integration-user", fixture.NodeId);
            await Assert.ThrowsAsync<UnifiedDocumentWorkflowValidationException>(
                () => repository.SaveParticipantAsync(stale).AsTask());

            var evidence = await repository.CreateEvidenceRequirementAsync(new(
                fixture.TenantId, fixture.DocumentId, fixture.InstanceId, fixture.NodeId,
                "damage_photos", "Damage photographs", "claimant", participant.ParticipantId,
                "{\"required\":true}", 1, 8, ["image/jpeg", "image/png"], 10_000_000,
                "{\"position\":\"SupportingEvidence\"}", "{\"malwareScan\":true}",
                "{\"maximumReminders\":3}", "{\"maximumRounds\":2}",
                DateTimeOffset.UtcNow.AddDays(5), "integration-user"));
            Assert.Equal(WorkflowEvidenceState.Required, evidence.State);
            await Assert.ThrowsAsync<UnifiedDocumentWorkflowNotFoundException>(() =>
                repository.TransitionEvidenceAsync(new(fixture.TenantId, Guid.NewGuid(),
                    evidence.EvidenceRequirementId, WorkflowEvidenceState.Requested, null,
                    evidence.RowVersion, "integration-user", fixture.NodeId)).AsTask());
            Assert.Equal(WorkflowEvidenceState.Required,
                Assert.Single((await repository.FindForDocumentAsync(
                    fixture.TenantId, fixture.DocumentId))!.EvidenceRequirements).State);
            evidence = await repository.TransitionEvidenceAsync(new(fixture.TenantId,
                fixture.DocumentId, evidence.EvidenceRequirementId, WorkflowEvidenceState.Requested, null,
                evidence.RowVersion, "integration-user", fixture.NodeId));
            Assert.Equal(WorkflowEvidenceState.Requested, evidence.State);

            var contentItemId = Guid.NewGuid();
            var itemVersionId = Guid.NewGuid();
            var artifactId = Guid.NewGuid();
            await using (var content = dataSource.CreateCommand("""
                INSERT INTO document_content_items (content_item_id, tenant_id, document_id)
                VALUES (@content_item, @tenant, @document);
                INSERT INTO document_content_item_versions (
                    item_version_id, tenant_id, document_id, content_item_id,
                    artifact_id, name, media_type, size_bytes, plaintext_sha256)
                VALUES (@item_version, @tenant, @document, @content_item,
                    @artifact, 'damage-photo.jpg', 'image/jpeg', 2048, repeat('a', 64));
                """))
            {
                content.Parameters.AddWithValue("content_item", contentItemId);
                content.Parameters.AddWithValue("item_version", itemVersionId);
                content.Parameters.AddWithValue("artifact", artifactId);
                content.Parameters.AddWithValue("tenant", fixture.TenantId);
                content.Parameters.AddWithValue("document", fixture.DocumentId);
                await content.ExecuteNonQueryAsync();
            }
            evidence = await repository.LinkEvidenceFileAsync(new(
                fixture.TenantId, fixture.DocumentId, evidence.EvidenceRequirementId,
                contentItemId, itemVersionId, participant.ParticipantId,
                WorkflowEvidenceArrivalChannel.ExternalRequest, evidence.RowVersion,
                "integration-user", fixture.NodeId));
            Assert.Equal(WorkflowEvidenceState.Received, evidence.State);
            var evidenceFile = Assert.Single(evidence.Files);
            Assert.Equal(itemVersionId, evidenceFile.ItemVersionId);
            Assert.Equal("Pending", evidenceFile.MalwareScanState);
            var processingLease = Assert.Single(await repository.ClaimEvidenceProcessingAsync(
                "evidence-worker", 10, TimeSpan.FromMinutes(5)));
            Assert.Equal(evidenceFile.EvidenceFileId, processingLease.EvidenceFileId);
            Assert.Equal(artifactId, processingLease.ArtifactId);
            Assert.Equal(evidence.RowVersion, processingLease.EvidenceRowVersion);
            Assert.Equal(5, processingLease.MaximumAttempts);
            await Assert.ThrowsAsync<UnifiedDocumentWorkflowValidationException>(() =>
                repository.ReviewEvidenceFileAsync(new(
                    fixture.TenantId, fixture.DocumentId, evidence.EvidenceRequirementId,
                    evidenceFile.EvidenceFileId, WorkflowEvidenceReviewState.Accepted,
                    "Reviewed identity and image quality", evidence.RowVersion,
                    "reviewer-user", fixture.NodeId)).AsTask());
            evidence = await repository.RecordEvidenceProcessingAsync(new(
                fixture.TenantId, fixture.DocumentId, evidence.EvidenceRequirementId,
                evidenceFile.EvidenceFileId, WorkflowEvidenceMalwareScanState.Passed,
                new Dictionary<string, string>
                {
                    ["scanner"] = "integration-test", ["ocrStatus"] = "NotConfigured"
                }, new Dictionary<string, string>(), processingLease.EvidenceRowVersion,
                "scanner-worker",fixture.NodeId,"evidence-worker",processingLease.Attempt));
            Assert.Equal(WorkflowEvidenceState.NeedsReview, evidence.State);
            evidence = await repository.ReviewEvidenceFileAsync(new(
                fixture.TenantId, fixture.DocumentId, evidence.EvidenceRequirementId,
                evidenceFile.EvidenceFileId, WorkflowEvidenceReviewState.Accepted,
                "Reviewed identity and image quality", evidence.RowVersion,
                "reviewer-user", fixture.NodeId));
            Assert.Equal(WorkflowEvidenceState.Accepted, evidence.State);
            Assert.Equal("Accepted", Assert.Single(evidence.Files).ReviewState);

            var processed = await repository.ProcessProjectionEventsAsync("integration-worker", 20);
            Assert.Equal(7, processed.Claimed);
            Assert.Equal(7, processed.Completed);
            Assert.Equal(0, processed.Failed);
            var projection = await repository.RebuildProjectionAsync(fixture.TenantId, fixture.DocumentId);
            Assert.NotNull(projection);
            Assert.Equal(1, projection!.EvidenceTotal);
            Assert.Equal(0, projection.MissingEvidenceCount);
            var health = await repository.GetProjectionHealthAsync(fixture.TenantId);
            Assert.Equal(0, health.PendingCount);
            Assert.Equal(0, health.DeadLetteredCount);
            var metrics = await repository.GetPilotMetricsAsync(fixture.TenantId,
                DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddMinutes(1));
            Assert.Equal(1, metrics.WorkflowInstanceCount);
            Assert.True(metrics.EvidenceRequirementWithSubmissionCount >= 1);
            Assert.NotEmpty(metrics.ExternalMeasurementsRequired);

            await using var verify = dataSource.CreateCommand("""
                SELECT
                    (SELECT count(*) FROM workflow_participant_history WHERE tenant_id = @tenant),
                    (SELECT count(*) FROM workflow_search_projection_events WHERE tenant_id = @tenant),
                    (SELECT count(*) FROM audit_events WHERE tenant_id = @tenant
                        AND metadata_json::text ILIKE '%claimant@example.com%'),
                    (SELECT count(*) FROM audit_events WHERE tenant_id = @tenant
                        AND action IN ('workflow.participant_saved',
                            'workflow.evidence_requirement_created',
                            'workflow.evidence_state_changed',
                            'workflow.evidence_file_linked',
                            'workflow.evidence_file_processed',
                            'workflow.evidence_file_reviewed')),
                    (SELECT count(*) FROM workflow_participant_contact_history
                        WHERE tenant_id = @tenant)
                """);
            verify.Parameters.AddWithValue("tenant", fixture.TenantId);
            await using var reader = await verify.ExecuteReaderAsync();
            Assert.True(await reader.ReadAsync());
            Assert.Equal(1, reader.GetInt64(0));
            Assert.Equal(7, reader.GetInt64(1));
            Assert.Equal(0, reader.GetInt64(2));
            Assert.Equal(6, reader.GetInt64(3));
            Assert.True(reader.GetInt64(4) > 0);

            var external = await repository.CreateExternalRequestAsync(new(
                fixture.TenantId, fixture.DocumentId, fixture.InstanceId, fixture.NodeId,
                participant.ParticipantId, evidence.EvidenceRequirementId,
                WorkflowExternalRequestKind.Evidence, WorkflowCommunicationChannel.Email,
                "UploadEvidence", "{\"minimumData\":true}", 3, 2,
                DateTimeOffset.UtcNow.AddDays(5), DateTimeOffset.UtcNow.AddDays(7),
                DateTimeOffset.UtcNow.AddDays(2), $"external-{Guid.NewGuid():N}", "integration-user"));
            Assert.True(external.CapabilityToken.Length >= 40);
            var publicView = await repository.FindExternalRequestAsync(external.CapabilityToken);
            Assert.NotNull(publicView);
            Assert.Equal(WorkflowExternalRequestState.Queued, publicView!.State);
            Assert.Equal("Damage photographs", publicView.EvidenceLabel);
            var emailDelivery = await repository.ProcessCommunicationDeliveriesAsync(
                "integration-worker", "https://contentverse.example/", 20);
            Assert.Equal(1, emailDelivery.Queued);
            await using (var emailCheck = dataSource.CreateCommand("""
                SELECT notification_id, to_addresses_json::text, body
                FROM email_notification_jobs
                WHERE correlation_id = (
                    SELECT communication_delivery_id::text
                    FROM workflow_communication_deliveries
                    WHERE external_request_id = @request AND template_key = 'external-request')
                """))
            {
                emailCheck.Parameters.AddWithValue("request", external.Request.ExternalRequestId);
                await using var emailReader = await emailCheck.ExecuteReaderAsync();
                Assert.True(await emailReader.ReadAsync());
                var emailNotificationId = emailReader.GetGuid(0);
                Assert.Contains("claimant@example.com", emailReader.GetString(1), StringComparison.Ordinal);
                Assert.Contains(Uri.EscapeDataString(external.CapabilityToken), emailReader.GetString(2), StringComparison.Ordinal);
                await emailReader.DisposeAsync();
                var emailQueue = new PostgreSqlEmailNotificationQueue(dataSource);
                var leasedEmail = await emailQueue.DequeueAsync(
                    "email-integration-worker", TimeSpan.FromMinutes(2));
                Assert.NotNull(leasedEmail);
                Assert.Equal(emailNotificationId, leasedEmail!.NotificationId);
                await emailQueue.MarkSucceededAsync(leasedEmail.TenantId,
                    leasedEmail.NotificationId, "email-integration-worker",
                    leasedEmail.Attempts);
                await using var redactedEmail = dataSource.CreateCommand("""
                    SELECT to_addresses_json::text, cc_addresses_json::text,
                           bcc_addresses_json::text, subject, body
                    FROM email_notification_jobs
                    WHERE tenant_id = @tenant AND notification_id = @notification
                    """);
                redactedEmail.Parameters.AddWithValue("tenant", leasedEmail.TenantId);
                redactedEmail.Parameters.AddWithValue("notification", leasedEmail.NotificationId);
                await using var redactedReader = await redactedEmail.ExecuteReaderAsync();
                Assert.True(await redactedReader.ReadAsync());
                Assert.Equal("[\"redacted@invalid\"]", redactedReader.GetString(0));
                Assert.Equal("[]", redactedReader.GetString(1));
                Assert.Equal("[]", redactedReader.GetString(2));
                Assert.Equal("Notification delivered", redactedReader.GetString(3));
                Assert.Equal("Notification delivered.", redactedReader.GetString(4));
            }
            emailDelivery = await repository.ProcessCommunicationDeliveriesAsync(
                "integration-worker", "https://contentverse.example/", 20);
            Assert.Equal(1, emailDelivery.Reconciled);
            publicView = await repository.FindExternalRequestAsync(external.CapabilityToken);
            Assert.Equal(WorkflowExternalRequestState.Delivered, publicView!.State);
            publicView = await repository.MarkExternalRequestViewedAsync(external.CapabilityToken);
            Assert.Equal(WorkflowExternalRequestState.Viewed, publicView!.State);
            publicView = await repository.CompleteExternalRequestAsync(new(
                external.CapabilityToken, "submission-1"));
            Assert.Equal(WorkflowExternalRequestState.Completed, publicView!.State);
            var replay = await repository.CompleteExternalRequestAsync(new(
                external.CapabilityToken, "submission-1"));
            Assert.Equal(WorkflowExternalRequestState.Completed, replay!.State);
            await using (var closedCapability = dataSource.CreateCommand("""
                SELECT protected_capability
                FROM workflow_external_requests
                WHERE tenant_id = @tenant AND external_request_id = @request
                """))
            {
                closedCapability.Parameters.AddWithValue("tenant", fixture.TenantId);
                closedCapability.Parameters.AddWithValue("request", external.Request.ExternalRequestId);
                Assert.Equal(string.Empty,
                    (string?)await closedCapability.ExecuteScalarAsync());
            }
            Assert.Null(await repository.FindExternalRequestAsync(
                WorkflowExternalCapability.Create().Token));

            var smsRequest = await repository.CreateExternalRequestAsync(new(
                fixture.TenantId, fixture.DocumentId, fixture.InstanceId, fixture.NodeId,
                participant.ParticipantId, null, WorkflowExternalRequestKind.Information,
                WorkflowCommunicationChannel.Sms, "ProvideInformation", "{}", 0, 0,
                null, DateTimeOffset.UtcNow.AddDays(2), null,
                $"external-{Guid.NewGuid():N}", "integration-user"));
            var smsDelivery = await repository.ProcessCommunicationDeliveriesAsync(
                "integration-worker", "https://contentverse.example/", 20);
            Assert.Equal(1, smsDelivery.Queued);
            var smsQueue = new PostgreSqlSmsNotificationQueue(dataSource);
            var leasedSms = await smsQueue.DequeueAsync(
                "sms-integration-worker", TimeSpan.FromMinutes(2));
            Assert.NotNull(leasedSms);
            Assert.Equal("+13125550199", leasedSms!.To);
            Assert.Contains(Uri.EscapeDataString(smsRequest.CapabilityToken), leasedSms.Body,
                StringComparison.Ordinal);
            await smsQueue.MarkSucceededAsync(leasedSms.TenantId, leasedSms.NotificationId,
                "sms-integration-worker", leasedSms.Attempts, null);
            await using (var redactedSms = dataSource.CreateCommand("""
                SELECT to_phone, body
                FROM workflow_sms_notification_jobs
                WHERE tenant_id = @tenant AND notification_id = @notification
                """))
            {
                redactedSms.Parameters.AddWithValue("tenant", leasedSms.TenantId);
                redactedSms.Parameters.AddWithValue("notification", leasedSms.NotificationId);
                await using var redactedReader = await redactedSms.ExecuteReaderAsync();
                Assert.True(await redactedReader.ReadAsync());
                Assert.Equal("redacted", redactedReader.GetString(0));
                Assert.Equal("Notification delivered.", redactedReader.GetString(1));
            }
            smsDelivery = await repository.ProcessCommunicationDeliveriesAsync(
                "integration-worker", "https://contentverse.example/", 20);
            Assert.Equal(1, smsDelivery.Reconciled);
            Assert.Equal(WorkflowExternalRequestState.Delivered,
                (await repository.FindExternalRequestAsync(smsRequest.CapabilityToken))!.State);
            await repository.CompleteExternalRequestAsync(new(smsRequest.CapabilityToken, "sms-submission"));

            var revocable = await repository.CreateExternalRequestAsync(new(
                fixture.TenantId, fixture.DocumentId, fixture.InstanceId, fixture.NodeId,
                participant.ParticipantId, null, WorkflowExternalRequestKind.Information,
                WorkflowCommunicationChannel.Email, "ProvideInformation", "{}", 0, 0,
                null, DateTimeOffset.UtcNow.AddDays(2), null,
                $"external-{Guid.NewGuid():N}", "integration-user"));
            var revoked = await repository.RevokeExternalRequestAsync(new(
                fixture.TenantId, fixture.DocumentId, revocable.Request.ExternalRequestId,
                revocable.Request.RowVersion, "Request withdrawn", "integration-user"));
            Assert.Equal(WorkflowExternalRequestState.Revoked, revoked.State);
            Assert.Equal(WorkflowExternalRequestState.Revoked,
                (await repository.MarkExternalRequestViewedAsync(
                    revocable.CapabilityToken))?.State);

            var expiring = await repository.CreateExternalRequestAsync(new(
                fixture.TenantId, fixture.DocumentId, fixture.InstanceId, fixture.NodeId,
                participant.ParticipantId, null, WorkflowExternalRequestKind.Information,
                WorkflowCommunicationChannel.Email, "ProvideInformation", "{}", 0, 0,
                null, DateTimeOffset.UtcNow.AddDays(1), null,
                $"external-{Guid.NewGuid():N}", "integration-user"));
            var reminding = await repository.CreateExternalRequestAsync(new(
                fixture.TenantId, fixture.DocumentId, fixture.InstanceId, fixture.NodeId,
                participant.ParticipantId, null, WorkflowExternalRequestKind.Information,
                WorkflowCommunicationChannel.Sms, "ProvideInformation", "{}", 2, 0,
                DateTimeOffset.UtcNow.AddDays(2), DateTimeOffset.UtcNow.AddDays(3),
                DateTimeOffset.UtcNow.AddHours(1), $"external-{Guid.NewGuid():N}", "integration-user"));
            var overdue = await repository.CreateExternalRequestAsync(new(
                fixture.TenantId, fixture.DocumentId, fixture.InstanceId, fixture.NodeId,
                participant.ParticipantId, null, WorkflowExternalRequestKind.Information,
                WorkflowCommunicationChannel.Email, "ProvideInformation", "{}", 0, 0,
                DateTimeOffset.UtcNow.AddDays(1), DateTimeOffset.UtcNow.AddDays(3), null,
                $"external-{Guid.NewGuid():N}", "integration-user"));
            var failedDelivery = await repository.CreateExternalRequestAsync(new(
                fixture.TenantId, fixture.DocumentId, fixture.InstanceId, fixture.NodeId,
                participant.ParticipantId, null, WorkflowExternalRequestKind.Information,
                WorkflowCommunicationChannel.Email, "ProvideInformation", "{}", 0, 0,
                null, DateTimeOffset.UtcNow.AddDays(3), null,
                $"external-{Guid.NewGuid():N}", "integration-user"));
            await using (var arrangeLifecycle = dataSource.CreateCommand("""
                UPDATE workflow_external_requests
                SET expires_at = now() - interval '1 minute'
                WHERE external_request_id = @expiring;
                UPDATE workflow_external_requests
                SET next_reminder_at = now() - interval '1 minute'
                WHERE external_request_id = @reminding;
                UPDATE workflow_external_requests
                SET due_at = now() - interval '1 minute'
                WHERE external_request_id = @overdue;
                UPDATE workflow_communication_deliveries SET state = 'DeadLettered'
                WHERE external_request_id = @failed;
                """))
            {
                arrangeLifecycle.Parameters.AddWithValue("expiring", expiring.Request.ExternalRequestId);
                arrangeLifecycle.Parameters.AddWithValue("reminding", reminding.Request.ExternalRequestId);
                arrangeLifecycle.Parameters.AddWithValue("overdue", overdue.Request.ExternalRequestId);
                arrangeLifecycle.Parameters.AddWithValue("failed", failedDelivery.Request.ExternalRequestId);
                await arrangeLifecycle.ExecuteNonQueryAsync();
            }
            var lifecycle = await repository.ProcessExternalRequestsAsync(20);
            Assert.Equal(1, lifecycle.Expired);
            Assert.Equal(1, lifecycle.RemindersQueued);
            Assert.Equal(1, lifecycle.NoResponse);
            Assert.Equal(1, lifecycle.DeliveryFailed);
            Assert.Equal(WorkflowExternalRequestState.DeliveryFailed,
                (await repository.MarkExternalRequestViewedAsync(
                    failedDelivery.CapabilityToken))?.State);

            await using (var lifecycleCheck = dataSource.CreateCommand("""
                SELECT
                    (SELECT state FROM workflow_external_requests WHERE external_request_id = @expiring),
                    (SELECT state FROM workflow_external_requests WHERE external_request_id = @overdue),
                    (SELECT state FROM workflow_external_requests WHERE external_request_id = @failed),
                    (SELECT count(*) FROM workflow_communication_deliveries
                        WHERE external_request_id = @reminding
                          AND template_key = 'external-request-reminder'),
                    (SELECT count(*) FROM audit_events
                        WHERE entity_type = 'WorkflowExternalRequest'
                          AND action IN ('workflow.external_request_expired',
                              'workflow.external_request_no_response',
                              'workflow.external_request_delivery_failed',
                              'workflow.external_request_reminder_queued'))
                """))
            {
                lifecycleCheck.Parameters.AddWithValue("expiring", expiring.Request.ExternalRequestId);
                lifecycleCheck.Parameters.AddWithValue("overdue", overdue.Request.ExternalRequestId);
                lifecycleCheck.Parameters.AddWithValue("failed", failedDelivery.Request.ExternalRequestId);
                lifecycleCheck.Parameters.AddWithValue("reminding", reminding.Request.ExternalRequestId);
                await using var lifecycleReader = await lifecycleCheck.ExecuteReaderAsync();
                Assert.True(await lifecycleReader.ReadAsync());
                Assert.Equal("Expired", lifecycleReader.GetString(0));
                Assert.Equal("NoResponse", lifecycleReader.GetString(1));
                Assert.Equal("DeliveryFailed", lifecycleReader.GetString(2));
                Assert.Equal(1, lifecycleReader.GetInt64(3));
                Assert.Equal(4, lifecycleReader.GetInt64(4));
            }

            var uploadRequirement = await repository.CreateEvidenceRequirementAsync(new(
                fixture.TenantId, fixture.DocumentId, fixture.InstanceId, Guid.NewGuid(),
                "repair_invoice", "Repair invoice", "claimant", participant.ParticipantId,
                "{\"required\":true}", 1, 2, ["image/jpeg"], 10_000_000,
                "{}", "{}", "{}", "{}", DateTimeOffset.UtcNow.AddDays(5),
                "integration-user"));
            var uploadRequest = await repository.CreateExternalRequestAsync(new(
                fixture.TenantId, fixture.DocumentId, fixture.InstanceId, fixture.NodeId,
                participant.ParticipantId, uploadRequirement.EvidenceRequirementId,
                WorkflowExternalRequestKind.Evidence, WorkflowCommunicationChannel.Email,
                "UploadEvidence", "{}", 0, 0, DateTimeOffset.UtcNow.AddDays(3),
                DateTimeOffset.UtcNow.AddDays(7), null,
                $"external-{Guid.NewGuid():N}", "integration-user"));
            var uploadContext = await repository.FindExternalEvidenceUploadContextAsync(
                uploadRequest.CapabilityToken);
            Assert.NotNull(uploadContext);
            Assert.Equal(0, uploadContext!.CurrentFileCount);
            Assert.Equal(["image/jpeg"], uploadContext.AcceptedMediaTypes);
            Assert.Equal(WorkflowExternalRequestState.PartiallyCompleted,
                (await repository.CompleteExternalRequestAsync(new(
                    uploadRequest.CapabilityToken, "premature-upload-completion")))!.State);
            uploadRequirement = await repository.LinkEvidenceFileAsync(new(
                fixture.TenantId, fixture.DocumentId, uploadRequirement.EvidenceRequirementId,
                contentItemId, itemVersionId, participant.ParticipantId,
                WorkflowEvidenceArrivalChannel.ExternalRequest,
                uploadContext.EvidenceRowVersion, "external-capability", fixture.NodeId));
            Assert.Equal(WorkflowEvidenceState.Received, uploadRequirement.State);
            Assert.Equal(WorkflowExternalRequestState.Completed,
                (await repository.CompleteExternalRequestAsync(new(
                    uploadRequest.CapabilityToken, "completed-upload")))!.State);

            await using var capabilityCheck = dataSource.CreateCommand("""
                SELECT capability_hash, protected_capability
                FROM workflow_external_requests WHERE external_request_id = @request
                """);
            capabilityCheck.Parameters.AddWithValue("request", external.Request.ExternalRequestId);
            await using var capabilityReader = await capabilityCheck.ExecuteReaderAsync();
            Assert.True(await capabilityReader.ReadAsync());
            Assert.Equal(WorkflowExternalCapability.Hash(external.CapabilityToken), capabilityReader.GetString(0));
            Assert.DoesNotContain(external.CapabilityToken, capabilityReader.GetString(1), StringComparison.Ordinal);
            Assert.Equal(external.CapabilityToken, capabilityProtector.Unprotect(
                fixture.TenantId, external.Request.ExternalRequestId, capabilityReader.GetString(1)));
        }
        finally
        {
            await using var drop = admin.CreateCommand($"DROP SCHEMA \"{schema}\" CASCADE");
            await drop.ExecuteNonQueryAsync();
        }
    }

    internal static async Task ApplyMigrationAsync(NpgsqlDataSource dataSource)
    {
        static DirectoryInfo? FindRoot(DirectoryInfo? directory)
        {
            while (directory is not null
                   && !File.Exists(Path.Combine(directory.FullName, "ContentverseNext.sln")))
                directory = directory.Parent;
            return directory;
        }
        var migrationNames = new[]
        {
            "0131_unified_document_workflow_foundation_postgresql.sql",
            "0132_workflow_integration_callbacks_postgresql.sql",
            "0133_workflow_supporting_file_links_postgresql.sql",
            "0134_workflow_generation_artifact_version_postgresql.sql",
            "0135_workflow_evidence_processing_retry_bounds_postgresql.sql",
            "0136_workflow_pilot_metrics_indexes_postgresql.sql",
            "0137_workflow_external_information_submissions_postgresql.sql",
            "0138_workflow_participant_contact_history_postgresql.sql",
            "0142_workflow_integration_lease_expiry_postgresql.sql",
            "0143_workflow_evidence_lease_expiry_postgresql.sql",
            "0144_workflow_generation_lease_expiry_postgresql.sql",
            "0145_workflow_projection_lease_expiry_postgresql.sql",
            "0146_notification_delivery_lease_expiry_postgresql.sql",
            "0147_workflow_runtime_lease_expiry_postgresql.sql",
            "0166_configured_external_request_iterations_postgresql.sql",
            "0167_workflow_external_invitation_verification_postgresql.sql",
            "0170_workflow_integration_iteration_identity_postgresql.sql"
        };
        var directory = FindRoot(new DirectoryInfo(Directory.GetCurrentDirectory()))
            ?? FindRoot(new DirectoryInfo(AppContext.BaseDirectory));
        Assert.NotNull(directory);
        foreach (var migrationName in migrationNames)
        {
            var copiedMigration = Path.Combine(AppContext.BaseDirectory, migrationName);
            var path = File.Exists(copiedMigration) ? copiedMigration : Path.Combine(
                directory!.FullName,
                "database", "migrations", migrationName);
            var sql = await File.ReadAllTextAsync(path);
            await using var command = dataSource.CreateCommand(sql);
            command.CommandTimeout = 60;
            await command.ExecuteNonQueryAsync();
        }
    }

    internal static async Task CreateFoundationAsync(NpgsqlDataSource dataSource)
    {
        await using var command = dataSource.CreateCommand("""
            CREATE TABLE tenants (tenant_id text PRIMARY KEY);
            CREATE TABLE deployments (deployment_id text PRIMARY KEY, tenant_id text NOT NULL REFERENCES tenants);
            CREATE TABLE rooms (
                room_id uuid PRIMARY KEY, tenant_id text NOT NULL REFERENCES tenants,
                deployment_id text NOT NULL REFERENCES deployments,
                display_name text NOT NULL DEFAULT 'Integration room',
                UNIQUE (tenant_id, room_id));
            CREATE TABLE document_types (
                document_type_id uuid PRIMARY KEY, tenant_id text NOT NULL REFERENCES tenants,
                UNIQUE (tenant_id, document_type_id));
            CREATE TABLE workflows (
                workflow_id uuid PRIMARY KEY, tenant_id text NOT NULL REFERENCES tenants,
                workflow_code text NOT NULL DEFAULT 'test-workflow',
                lifecycle_status text NOT NULL DEFAULT 'Active', active_version integer NULL,
                draft_version integer NULL, row_version bigint NOT NULL DEFAULT 1,
                created_by text NOT NULL DEFAULT 'integration-user',
                updated_by text NOT NULL DEFAULT 'integration-user',
                UNIQUE (tenant_id, workflow_id));
            CREATE TABLE workflow_versions (
                workflow_id uuid NOT NULL REFERENCES workflows, version_number integer NOT NULL,
                version_status text NOT NULL DEFAULT 'Active', name text NOT NULL DEFAULT 'Workflow',
                description text NULL, graph_json jsonb NOT NULL DEFAULT '{"nodes":[],"edges":[]}'::jsonb,
                created_by text NOT NULL DEFAULT 'integration-user',
                updated_by text NOT NULL DEFAULT 'integration-user',
                room_scope text NOT NULL DEFAULT 'AllRooms',
                PRIMARY KEY (workflow_id, version_number));
            CREATE TABLE document_type_workflow_assignments (
                document_type_id uuid NOT NULL REFERENCES document_types,
                workflow_id uuid NOT NULL, workflow_version_number integer NOT NULL,
                assigned_by text NOT NULL, assigned_at timestamptz NOT NULL DEFAULT now(),
                PRIMARY KEY (document_type_id, workflow_id),
                FOREIGN KEY (workflow_id, workflow_version_number)
                    REFERENCES workflow_versions(workflow_id, version_number));
            CREATE TABLE documents (
                document_id uuid PRIMARY KEY, tenant_id text NOT NULL REFERENCES tenants,
                room_id uuid NOT NULL, name text NOT NULL, status text NOT NULL,
                content_type text NOT NULL DEFAULT 'application/pdf', size_bytes bigint NOT NULL DEFAULT 0,
                created_by text NOT NULL DEFAULT 'integration-user',
                row_version bigint NOT NULL DEFAULT 1, current_version_id uuid NULL,
                created_at timestamptz NOT NULL DEFAULT now(), updated_at timestamptz NOT NULL DEFAULT now(),
                document_type_id uuid NULL, document_type_code text NULL,
                document_type_name text NULL, document_type_row_version bigint NULL,
                folder_id uuid NULL,
                selected_workflow_id uuid NULL, selected_workflow_version_number integer NULL,
                UNIQUE (tenant_id, document_id),
                FOREIGN KEY (tenant_id, room_id) REFERENCES rooms(tenant_id, room_id),
                FOREIGN KEY (selected_workflow_id, selected_workflow_version_number)
                    REFERENCES workflow_versions(workflow_id, version_number));
            CREATE TABLE document_type_fields (document_type_id uuid,field_id uuid,field_key text,is_retired boolean DEFAULT false,field_type text DEFAULT 'Text');
            CREATE TABLE document_metadata_values (
                tenant_id text NOT NULL, document_id uuid NOT NULL,
                room_id uuid NULL, document_type_id uuid NULL,
                field_id uuid NOT NULL DEFAULT gen_random_uuid(),
                field_key text NOT NULL, field_label text NOT NULL DEFAULT 'Field',
                field_type text NOT NULL DEFAULT 'Text', value_json jsonb NULL,
                is_searchable boolean NOT NULL DEFAULT true,
                is_sensitive boolean NOT NULL DEFAULT false,
                uniqueness_scope text NOT NULL DEFAULT 'None',
                normalized_value_hash text NULL,
                PRIMARY KEY (document_id, field_id),
                UNIQUE (document_id, field_key),
                FOREIGN KEY (tenant_id, document_id) REFERENCES documents(tenant_id, document_id));
            CREATE TABLE document_versions (
                version_id uuid PRIMARY KEY, tenant_id text NOT NULL,
                document_id uuid NOT NULL, version_number integer NOT NULL,
                revision_number integer NOT NULL, created_by text NOT NULL,
                created_at timestamptz NOT NULL DEFAULT now());
            CREATE TABLE document_full_text_pages (
                tenant_id text NOT NULL, document_id uuid NOT NULL,
                version_id uuid NOT NULL, search_vector tsvector NOT NULL);
            CREATE FUNCTION repository_has_permission(
                text, uuid, uuid, uuid, text[], text)
            RETURNS boolean LANGUAGE sql IMMUTABLE AS 'SELECT true';
            CREATE TABLE workflow_instances (
                workflow_instance_id uuid PRIMARY KEY, tenant_id text NOT NULL,
                room_id uuid NOT NULL, document_id uuid NOT NULL,
                document_type_id uuid NOT NULL, workflow_id uuid NOT NULL,
                workflow_version_number integer NOT NULL, workflow_name text NOT NULL,
                document_name text NOT NULL, status text NOT NULL,
                current_node_id uuid NULL, current_node_name text NULL,
                row_version bigint NOT NULL DEFAULT 1, started_by text NOT NULL,
                started_at timestamptz NOT NULL DEFAULT now(), updated_at timestamptz NOT NULL DEFAULT now(),
                completed_at timestamptz NULL, final_outcome text NULL,
                failure_code text NULL, failure_message text NULL,
                current_iteration integer NOT NULL DEFAULT 1,
                UNIQUE (tenant_id, workflow_instance_id), UNIQUE (tenant_id, document_id),
                FOREIGN KEY (tenant_id, document_id) REFERENCES documents(tenant_id, document_id),
                FOREIGN KEY (workflow_id, workflow_version_number) REFERENCES workflow_versions);
            CREATE TABLE workflow_scheduled_actions (
                scheduled_action_id uuid PRIMARY KEY, tenant_id text NOT NULL,
                workflow_instance_id uuid NOT NULL, node_id uuid NOT NULL,
                node_name text NOT NULL,
                action_type text NOT NULL CHECK (action_type IN ('Timer', 'Escalation')),
                due_at timestamptz NOT NULL, status text NOT NULL DEFAULT 'Pending',
                attempts integer NOT NULL DEFAULT 0, available_at timestamptz NOT NULL DEFAULT now(),
                locked_by text NULL, locked_at timestamptz NULL, last_error text NULL,
                created_at timestamptz NOT NULL DEFAULT now(), completed_at timestamptz NULL,
                iteration_number integer NOT NULL DEFAULT 1,
                UNIQUE (workflow_instance_id, node_id, iteration_number),
                FOREIGN KEY (tenant_id, workflow_instance_id)
                    REFERENCES workflow_instances(tenant_id, workflow_instance_id));
            CREATE TABLE workflow_transition_history (
                transition_id uuid PRIMARY KEY, tenant_id text NOT NULL,
                workflow_instance_id uuid NOT NULL, sequence_number integer NOT NULL,
                source_node_id uuid NULL, source_node_name text NULL,
                target_node_id uuid NOT NULL, target_node_name text NOT NULL,
                transition_kind text NOT NULL, outcome text NULL,
                condition_expression text NULL, actor_user_id text NULL,
                occurred_at timestamptz NOT NULL DEFAULT now(),
                iteration_number integer NOT NULL DEFAULT 1,
                UNIQUE (workflow_instance_id, sequence_number),
                FOREIGN KEY (tenant_id, workflow_instance_id)
                    REFERENCES workflow_instances(tenant_id, workflow_instance_id));
            CREATE TABLE workflow_document_action_history (
                action_id uuid PRIMARY KEY, tenant_id text NOT NULL,
                workflow_instance_id uuid NOT NULL, node_id uuid NOT NULL,
                node_name text NOT NULL, action_type text NOT NULL,
                previous_value_json jsonb NOT NULL DEFAULT '{}'::jsonb,
                new_value_json jsonb NOT NULL DEFAULT '{}'::jsonb,
                actor_user_id text NOT NULL, occurred_at timestamptz NOT NULL DEFAULT now(),
                iteration_number integer NOT NULL DEFAULT 1,
                UNIQUE (workflow_instance_id, node_id, iteration_number),
                FOREIGN KEY (tenant_id, workflow_instance_id)
                    REFERENCES workflow_instances(tenant_id, workflow_instance_id));
            CREATE TABLE workflow_start_requests (
                start_request_id uuid PRIMARY KEY, tenant_id text NOT NULL,
                document_id uuid NOT NULL, requested_by text NOT NULL,
                status text NOT NULL DEFAULT 'Pending', attempts integer NOT NULL DEFAULT 0,
                available_at timestamptz NOT NULL DEFAULT now(), locked_by text NULL,
                locked_at timestamptz NULL, last_error text NULL,
                created_at timestamptz NOT NULL DEFAULT now());
            CREATE TABLE workflow_task_sla_actions (
                sla_action_id uuid PRIMARY KEY, tenant_id text NOT NULL,
                workflow_instance_id uuid NOT NULL, task_group_id uuid NOT NULL,
                node_id uuid NOT NULL, node_name text NOT NULL, action_type text NOT NULL,
                due_at timestamptz NOT NULL, status text NOT NULL DEFAULT 'Pending',
                attempts integer NOT NULL DEFAULT 0, available_at timestamptz NOT NULL DEFAULT now(),
                locked_by text NULL, locked_at timestamptz NULL, last_error text NULL,
                completed_at timestamptz NULL);
            CREATE TABLE workflow_notification_outbox (
                notification_id uuid PRIMARY KEY, tenant_id text NOT NULL,
                workflow_instance_id uuid NOT NULL, node_id uuid NOT NULL,
                template_key text NOT NULL, payload_json jsonb NOT NULL DEFAULT '{}'::jsonb,
                status text NOT NULL DEFAULT 'Pending', attempts integer NOT NULL DEFAULT 0,
                available_at timestamptz NOT NULL DEFAULT now(), locked_by text NULL,
                locked_at timestamptz NULL, last_error text NULL,
                created_at timestamptz NOT NULL DEFAULT now(), sent_at timestamptz NULL,
                email_notification_id uuid NULL,
                iteration_number integer NOT NULL DEFAULT 1,
                UNIQUE (workflow_instance_id, node_id, template_key, iteration_number));
            CREATE TABLE document_content_items (
                content_item_id uuid PRIMARY KEY, tenant_id text NOT NULL, document_id uuid NOT NULL,
                UNIQUE (tenant_id, document_id, content_item_id),
                FOREIGN KEY (tenant_id, document_id) REFERENCES documents(tenant_id, document_id));
            CREATE TABLE document_content_item_versions (
                item_version_id uuid PRIMARY KEY, tenant_id text NOT NULL, document_id uuid NOT NULL,
                content_item_id uuid NOT NULL, artifact_id uuid NOT NULL, name text NOT NULL,
                media_type text NOT NULL,
                size_bytes bigint NOT NULL, plaintext_sha256 text NOT NULL,
                UNIQUE (tenant_id, content_item_id, item_version_id),
                FOREIGN KEY (tenant_id, document_id, content_item_id)
                    REFERENCES document_content_items(tenant_id, document_id, content_item_id));
            CREATE TABLE workflow_task_groups (
                task_group_id uuid PRIMARY KEY, tenant_id text NOT NULL,
                workflow_instance_id uuid NOT NULL, node_id uuid NOT NULL,
                node_name text NOT NULL, node_type text NOT NULL,
                assignment_mode text NOT NULL, completion_rule text NOT NULL,
                minimum_completions integer NOT NULL DEFAULT 1,
                rejection_rule text NOT NULL DEFAULT 'AnyRejects',
                minimum_rejections integer NOT NULL DEFAULT 1,
                participant_snapshot_json jsonb NOT NULL DEFAULT '[]'::jsonb,
                status text NOT NULL DEFAULT 'Active', outcome text NULL,
                row_version bigint NOT NULL DEFAULT 1,
                created_at timestamptz NOT NULL DEFAULT now(), completed_at timestamptz NULL,
                iteration_number integer NOT NULL DEFAULT 1,
                UNIQUE (workflow_instance_id, node_id, iteration_number),
                FOREIGN KEY (tenant_id, workflow_instance_id)
                    REFERENCES workflow_instances(tenant_id, workflow_instance_id));
            CREATE TABLE workflow_work_items (
                work_item_id uuid PRIMARY KEY, tenant_id text NOT NULL,
                workflow_instance_id uuid NOT NULL, document_id uuid NOT NULL, room_id uuid NOT NULL,
                node_id uuid NOT NULL, node_name text NOT NULL, node_type text NOT NULL,
                assigned_user_id text NULL, assigned_role text NULL,
                status text NOT NULL, outcome text NULL, comment text NULL,
                row_version bigint NOT NULL DEFAULT 1,
                created_at timestamptz NOT NULL DEFAULT now(), due_at timestamptz NULL,
                completed_by text NULL, completed_at timestamptz NULL,
                task_group_id uuid NULL REFERENCES workflow_task_groups,
                participant_order integer NULL,
                queue_state text NOT NULL DEFAULT 'New', opened_at timestamptz NULL,
                review_marked_at timestamptz NULL,
                signature_requirement text NOT NULL DEFAULT 'None',
                required_signature_fields text[] NOT NULL DEFAULT ARRAY[]::text[],
                signature_required_outcomes text[] NOT NULL DEFAULT ARRAY['Approved']::text[],
                rejection_reason_requirement text NOT NULL DEFAULT 'Optional',
                iteration_number integer NOT NULL DEFAULT 1,
                work_item_purpose text NOT NULL DEFAULT 'Normal', resume_node_id uuid NULL,
                request_changes_enabled boolean NOT NULL DEFAULT false,
                request_changes_target text NULL, request_changes_target_node_id uuid NULL,
                allowed_actions text[] NOT NULL DEFAULT ARRAY[]::text[],
                action_labels jsonb NOT NULL DEFAULT '{}'::jsonb,
                comment_visibility text NOT NULL DEFAULT 'ParticipantsAndAdministrators',
                previous_participant_notifications text NOT NULL DEFAULT 'OnResubmission',
                input_document_version_id uuid NULL, completed_document_version_id uuid NULL,
                FOREIGN KEY (tenant_id, workflow_instance_id)
                    REFERENCES workflow_instances(tenant_id, workflow_instance_id),
                FOREIGN KEY (tenant_id, document_id)
                    REFERENCES documents(tenant_id, document_id));
            CREATE TABLE workflow_task_signature_evidence (
                signature_evidence_id uuid PRIMARY KEY, tenant_id text NOT NULL,
                work_item_id uuid NOT NULL REFERENCES workflow_work_items,
                signed_at timestamptz NOT NULL DEFAULT now(), signed_outcome text NOT NULL);
            CREATE TABLE document_edit_leases (
                edit_lease_id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
                tenant_id text NOT NULL, workflow_instance_id uuid NULL,
                workflow_work_item_id uuid NULL, released_at timestamptz NULL,
                release_reason text NULL);
            CREATE TABLE users (
                user_id uuid PRIMARY KEY, tenant_id text NOT NULL,
                email text NOT NULL, is_active boolean NOT NULL DEFAULT true);
            CREATE TABLE external_user_identities (
                external_identity_id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
                tenant_id text NOT NULL, user_id uuid NOT NULL,
                provider_subject text NOT NULL);
            CREATE TABLE notification_events (
                event_id uuid PRIMARY KEY, tenant_id text NOT NULL,
                event_type text NOT NULL, actor_user_id text NULL,
                entity_type text NOT NULL, entity_id text NOT NULL,
                payload_json jsonb NOT NULL DEFAULT '{}'::jsonb,
                deduplication_key text NOT NULL,
                UNIQUE (tenant_id, deduplication_key));
            CREATE TABLE user_notifications (
                notification_id uuid PRIMARY KEY,
                event_id uuid NOT NULL REFERENCES notification_events,
                tenant_id text NOT NULL, recipient_user_id text NOT NULL,
                recipient_canonical_user_id uuid NULL, room_id uuid NULL,
                severity text NOT NULL, title text NOT NULL, message text NOT NULL,
                action_url text NOT NULL, requires_action boolean NOT NULL,
                read_at timestamptz NULL, resolved_at timestamptz NULL,
                UNIQUE (event_id, recipient_user_id));
            CREATE TABLE audit_events (
                audit_event_id uuid PRIMARY KEY, tenant_id text NOT NULL, user_id text NULL,
                action text NOT NULL, entity_type text NOT NULL, entity_id text NULL,
                succeeded boolean NOT NULL, failure_reason text NULL,
                metadata_json jsonb NOT NULL, occurred_at timestamptz NOT NULL);
            CREATE TABLE email_notification_jobs (
                notification_id uuid PRIMARY KEY, tenant_id text NOT NULL REFERENCES tenants,
                room_id uuid NULL REFERENCES rooms, requested_by_user_id text NOT NULL,
                idempotency_key text NULL, correlation_id text NULL,
                to_addresses_json jsonb NOT NULL, cc_addresses_json jsonb NOT NULL DEFAULT '[]'::jsonb,
                bcc_addresses_json jsonb NOT NULL DEFAULT '[]'::jsonb,
                subject text NOT NULL, body text NOT NULL, body_format text NOT NULL,
                status text NOT NULL DEFAULT 'Queued', attempts integer NOT NULL DEFAULT 0,
                max_attempts integer NOT NULL DEFAULT 5, available_at timestamptz NOT NULL DEFAULT now(),
                locked_at timestamptz NULL, locked_by text NULL, last_error_code text NULL,
                last_error_message text NULL, created_at timestamptz NOT NULL DEFAULT now(),
                sent_at timestamptz NULL);
            CREATE UNIQUE INDEX ux_email_notification_jobs_idempotency
                ON email_notification_jobs(tenant_id, idempotency_key)
                WHERE idempotency_key IS NOT NULL;
            """);
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<Fixture> SeedAsync(NpgsqlDataSource dataSource)
    {
        var value = new Fixture($"unified-{Guid.NewGuid():N}", $"other-{Guid.NewGuid():N}",
            $"deployment-{Guid.NewGuid():N}", Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        await using var command = dataSource.CreateCommand("""
            INSERT INTO tenants VALUES (@tenant), (@other_tenant);
            INSERT INTO deployments VALUES (@deployment, @tenant);
            INSERT INTO rooms (room_id, tenant_id, deployment_id, display_name)
            VALUES (@room, @tenant, @deployment, 'Integration room');
            INSERT INTO document_types VALUES (@type, @tenant);
            INSERT INTO workflows (workflow_id, tenant_id, workflow_code, lifecycle_status,
                active_version, created_by, updated_by)
            VALUES (@workflow, @tenant, 'insurance-workflow', 'Active', 1,
                'integration-user', 'integration-user');
            INSERT INTO workflow_versions (workflow_id, version_number, version_status,
                name, graph_json, created_by, updated_by, room_scope)
            VALUES (@workflow, 1, 'Active', 'Insurance workflow',
                @graph, 'integration-user',
                'integration-user', 'AllRooms');
            INSERT INTO documents (document_id, tenant_id, room_id, name, status,
                document_type_id, document_type_code, document_type_name,
                document_type_row_version)
            VALUES (@document, @tenant, @room, 'Insurance Claim', 'Active',
                @type, 'insurance-claim', 'Insurance Claim', 1);
            INSERT INTO workflow_instances (
                workflow_instance_id, tenant_id, room_id, document_id, document_type_id,
                workflow_id, workflow_version_number, workflow_name, document_name,
                status, started_by)
            VALUES (@instance, @tenant, @room, @document, @type, @workflow, 1,
                'Insurance workflow', 'Insurance Claim', 'Running', 'integration-user');
            """);
        command.Parameters.AddWithValue("tenant", value.TenantId);
        command.Parameters.AddWithValue("other_tenant", value.OtherTenantId);
        command.Parameters.AddWithValue("deployment", value.DeploymentId);
        command.Parameters.AddWithValue("room", value.RoomId);
        command.Parameters.AddWithValue("type", value.DocumentTypeId);
        command.Parameters.AddWithValue("workflow", value.WorkflowId);
        command.Parameters.Add("graph", NpgsqlDbType.Jsonb).Value = JsonSerializer.Serialize(new
        {
            nodes = new[]
            {
                new
                {
                    nodeId = value.NodeId,
                    nodeKey = "external-request",
                    name = "External request",
                    nodeType = WorkflowNodeType.ExternalRequest.ToString(),
                    positionX = 0,
                    positionY = 0,
                    configuration = new Dictionary<string, string>()
                }
            },
            edges = Array.Empty<object>()
        });
        command.Parameters.AddWithValue("document", value.DocumentId);
        command.Parameters.AddWithValue("instance", value.InstanceId);
        await command.ExecuteNonQueryAsync();
        return value;
    }

    private sealed record Fixture(string TenantId, string OtherTenantId, string DeploymentId,
        Guid RoomId, Guid DocumentTypeId, Guid WorkflowId, Guid DocumentId,
        Guid InstanceId, Guid NodeId);

    private sealed class TestCapabilityProtector : IWorkflowCapabilityProtector
    {
        public string Protect(string tenantId, Guid externalRequestId, string capabilityToken)
            => Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(
                $"{tenantId}|{externalRequestId:N}|{capabilityToken}"));

        public string Unprotect(string tenantId, Guid externalRequestId, string protectedCapability)
        {
            var value = System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(protectedCapability));
            var prefix = $"{tenantId}|{externalRequestId:N}|";
            if (!value.StartsWith(prefix, StringComparison.Ordinal)) throw new InvalidOperationException();
            return value[prefix.Length..];
        }
    }
}
