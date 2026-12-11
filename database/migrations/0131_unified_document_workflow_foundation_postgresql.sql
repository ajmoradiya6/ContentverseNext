-- Unified Document Workflow automation remains attached to the existing governed
-- Document Record and existing Workflow runtime. These records are optional for
-- backward compatibility and never copy document content into another repository.

ALTER TABLE workflow_instances
    DROP CONSTRAINT IF EXISTS workflow_instances_tenant_id_document_id_key;

CREATE UNIQUE INDEX IF NOT EXISTS ux_workflow_instances_one_active_document
    ON workflow_instances(tenant_id, document_id)
    WHERE status IN ('Running', 'Failed');

ALTER TABLE workflow_instances
    ADD COLUMN IF NOT EXISTS current_stage_key text NULL,
    ADD COLUMN IF NOT EXISTS current_stage_name text NULL,
    ADD COLUMN IF NOT EXISTS owner_user_id text NULL,
    ADD COLUMN IF NOT EXISTS due_at timestamptz NULL,
    ADD COLUMN IF NOT EXISTS sla_state text NULL
        CHECK (sla_state IS NULL OR sla_state IN ('OnTrack', 'DueSoon', 'Overdue', 'Breached', 'Paused'));

CREATE TABLE document_workflow_projections (
    tenant_id text NOT NULL,
    document_id uuid NOT NULL,
    room_id uuid NOT NULL,
    workflow_instance_id uuid NULL,
    workflow_id uuid NULL,
    workflow_version_number integer NULL,
    workflow_status text NULL,
    workflow_stage_key text NULL,
    workflow_stage_name text NULL,
    owner_user_id text NULL,
    current_assignee text NULL,
    due_at timestamptz NULL,
    sla_state text NULL,
    evidence_total integer NOT NULL DEFAULT 0 CHECK (evidence_total >= 0),
    evidence_accepted integer NOT NULL DEFAULT 0 CHECK (evidence_accepted >= 0),
    missing_evidence_count integer NOT NULL DEFAULT 0 CHECK (missing_evidence_count >= 0),
    external_response_status text NULL,
    last_external_contact_at timestamptz NULL,
    workflow_started_at timestamptz NULL,
    workflow_completed_at timestamptz NULL,
    projection_version bigint NOT NULL DEFAULT 1 CHECK (projection_version > 0),
    updated_at timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (tenant_id, document_id),
    FOREIGN KEY (tenant_id, document_id)
        REFERENCES documents(tenant_id, document_id) ON DELETE CASCADE,
    FOREIGN KEY (tenant_id, room_id)
        REFERENCES rooms(tenant_id, room_id),
    FOREIGN KEY (tenant_id, workflow_instance_id)
        REFERENCES workflow_instances(tenant_id, workflow_instance_id) ON DELETE SET NULL,
    CHECK (evidence_accepted <= evidence_total)
);

CREATE TABLE workflow_document_participants (
    participant_id uuid PRIMARY KEY,
    tenant_id text NOT NULL,
    document_id uuid NOT NULL,
    workflow_instance_id uuid NULL,
    role_code text NOT NULL CHECK (length(btrim(role_code)) BETWEEN 1 AND 80),
    role_name text NOT NULL CHECK (length(btrim(role_name)) BETWEEN 1 AND 160),
    participant_type text NOT NULL CHECK (participant_type IN ('Person', 'Organization')),
    display_name text NOT NULL CHECK (length(btrim(display_name)) BETWEEN 1 AND 240),
    organization_name text NULL,
    preferred_channel text NOT NULL DEFAULT 'Email'
        CHECK (preferred_channel IN ('Email', 'Sms', 'None')),
    language_code text NULL,
    time_zone_id text NULL,
    verification_status text NOT NULL DEFAULT 'Unverified'
        CHECK (verification_status IN ('Unverified', 'Pending', 'Verified', 'Failed', 'Expired')),
    consent_status text NOT NULL DEFAULT 'Unknown'
        CHECK (consent_status IN ('Unknown', 'Granted', 'Denied', 'Withdrawn', 'NotRequired')),
    communication_restrictions_json jsonb NOT NULL DEFAULT '{}'::jsonb,
    source_type text NOT NULL CHECK (source_type IN (
        'DocumentField', 'FormSubmission', 'PortalIdentity', 'EmailIngestion',
        'Api', 'Integration', 'Employee')),
    source_reference text NULL,
    is_active boolean NOT NULL DEFAULT true,
    row_version bigint NOT NULL DEFAULT 1 CHECK (row_version > 0),
    created_by text NOT NULL,
    updated_by text NOT NULL,
    created_at timestamptz NOT NULL DEFAULT now(),
    updated_at timestamptz NOT NULL DEFAULT now(),
    UNIQUE (tenant_id, participant_id),
    FOREIGN KEY (tenant_id, document_id)
        REFERENCES documents(tenant_id, document_id) ON DELETE CASCADE,
    FOREIGN KEY (tenant_id, workflow_instance_id)
        REFERENCES workflow_instances(tenant_id, workflow_instance_id) ON DELETE CASCADE
);

CREATE TABLE workflow_participant_contact_points (
    contact_point_id uuid PRIMARY KEY,
    tenant_id text NOT NULL,
    participant_id uuid NOT NULL,
    channel text NOT NULL CHECK (channel IN ('Email', 'Sms')),
    label text NOT NULL DEFAULT 'Primary' CHECK (length(btrim(label)) BETWEEN 1 AND 80),
    normalized_value text NOT NULL CHECK (length(btrim(normalized_value)) BETWEEN 3 AND 320),
    value_hash text NOT NULL CHECK (value_hash ~ '^[0-9a-f]{64}$'),
    is_primary boolean NOT NULL DEFAULT false,
    verification_status text NOT NULL DEFAULT 'Unverified'
        CHECK (verification_status IN ('Unverified', 'Pending', 'Verified', 'Failed', 'Expired')),
    verified_at timestamptz NULL,
    is_active boolean NOT NULL DEFAULT true,
    row_version bigint NOT NULL DEFAULT 1 CHECK (row_version > 0),
    created_at timestamptz NOT NULL DEFAULT now(),
    updated_at timestamptz NOT NULL DEFAULT now(),
    UNIQUE (tenant_id, contact_point_id),
    UNIQUE (tenant_id, participant_id, channel, normalized_value),
    FOREIGN KEY (tenant_id, participant_id)
        REFERENCES workflow_document_participants(tenant_id, participant_id) ON DELETE CASCADE
);

CREATE UNIQUE INDEX ux_workflow_participant_primary_contact
    ON workflow_participant_contact_points(tenant_id, participant_id, channel)
    WHERE is_primary = true AND is_active = true;

CREATE TABLE workflow_participant_history (
    participant_history_id uuid PRIMARY KEY,
    tenant_id text NOT NULL,
    participant_id uuid NOT NULL,
    workflow_instance_id uuid NULL,
    node_id uuid NULL,
    actor_id text NOT NULL,
    before_json jsonb NOT NULL DEFAULT '{}'::jsonb,
    after_json jsonb NOT NULL DEFAULT '{}'::jsonb,
    occurred_at timestamptz NOT NULL DEFAULT now(),
    FOREIGN KEY (tenant_id, participant_id)
        REFERENCES workflow_document_participants(tenant_id, participant_id) ON DELETE CASCADE,
    FOREIGN KEY (tenant_id, workflow_instance_id)
        REFERENCES workflow_instances(tenant_id, workflow_instance_id) ON DELETE CASCADE
);

CREATE TABLE workflow_evidence_requirements (
    evidence_requirement_id uuid PRIMARY KEY,
    tenant_id text NOT NULL,
    document_id uuid NOT NULL,
    workflow_instance_id uuid NULL,
    definition_node_id uuid NULL,
    requirement_code text NOT NULL CHECK (length(btrim(requirement_code)) BETWEEN 1 AND 80),
    label text NOT NULL CHECK (length(btrim(label)) BETWEEN 1 AND 200),
    responsible_role_code text NULL,
    responsible_participant_id uuid NULL,
    requirement_rule_json jsonb NOT NULL DEFAULT '{"required":true}'::jsonb,
    minimum_file_count integer NOT NULL DEFAULT 1 CHECK (minimum_file_count >= 0),
    maximum_file_count integer NOT NULL DEFAULT 1 CHECK (maximum_file_count BETWEEN 1 AND 100),
    accepted_media_types_json jsonb NOT NULL DEFAULT '[]'::jsonb,
    maximum_file_size_bytes bigint NULL CHECK (maximum_file_size_bytes IS NULL OR maximum_file_size_bytes > 0),
    destination_json jsonb NOT NULL DEFAULT '{}'::jsonb,
    verification_policy_json jsonb NOT NULL DEFAULT '{}'::jsonb,
    reminder_policy_json jsonb NOT NULL DEFAULT '{}'::jsonb,
    correction_policy_json jsonb NOT NULL DEFAULT '{}'::jsonb,
    state text NOT NULL DEFAULT 'Required' CHECK (state IN (
        'NotRequired', 'Required', 'Requested', 'Waiting', 'Received',
        'AutomatedChecks', 'NeedsReview', 'Accepted', 'Rejected',
        'CorrectionRequested', 'Waived', 'Superseded')),
    due_at timestamptz NULL,
    decision_reason text NULL,
    decided_by text NULL,
    decided_at timestamptz NULL,
    row_version bigint NOT NULL DEFAULT 1 CHECK (row_version > 0),
    created_at timestamptz NOT NULL DEFAULT now(),
    updated_at timestamptz NOT NULL DEFAULT now(),
    UNIQUE (tenant_id, evidence_requirement_id),
    UNIQUE (workflow_instance_id, requirement_code),
    FOREIGN KEY (tenant_id, document_id)
        REFERENCES documents(tenant_id, document_id) ON DELETE CASCADE,
    FOREIGN KEY (tenant_id, workflow_instance_id)
        REFERENCES workflow_instances(tenant_id, workflow_instance_id) ON DELETE CASCADE,
    FOREIGN KEY (tenant_id, responsible_participant_id)
        REFERENCES workflow_document_participants(tenant_id, participant_id) ON DELETE SET NULL,
    CHECK (minimum_file_count <= maximum_file_count)
);

CREATE TABLE workflow_evidence_files (
    evidence_file_id uuid PRIMARY KEY,
    tenant_id text NOT NULL,
    evidence_requirement_id uuid NOT NULL,
    document_id uuid NOT NULL,
    content_item_id uuid NOT NULL,
    item_version_id uuid NOT NULL,
    supplied_by_participant_id uuid NULL,
    arrival_channel text NOT NULL CHECK (arrival_channel IN (
        'Repository', 'ExternalRequest', 'Form', 'Email', 'Scanner', 'Api', 'Integration')),
    plaintext_sha256 text NOT NULL CHECK (plaintext_sha256 ~ '^[0-9a-f]{64}$'),
    malware_scan_state text NOT NULL DEFAULT 'Pending'
        CHECK (malware_scan_state IN ('Pending', 'Passed', 'Failed', 'Unavailable')),
    processing_results_json jsonb NOT NULL DEFAULT '{}'::jsonb,
    review_state text NOT NULL DEFAULT 'Pending'
        CHECK (review_state IN ('Pending', 'Accepted', 'Rejected', 'Superseded')),
    review_reason text NULL,
    reviewed_by text NULL,
    reviewed_at timestamptz NULL,
    created_at timestamptz NOT NULL DEFAULT now(),
    UNIQUE (tenant_id, evidence_file_id),
    UNIQUE (evidence_requirement_id, item_version_id),
    FOREIGN KEY (tenant_id, evidence_requirement_id)
        REFERENCES workflow_evidence_requirements(tenant_id, evidence_requirement_id) ON DELETE CASCADE,
    FOREIGN KEY (tenant_id, document_id, content_item_id)
        REFERENCES document_content_items(tenant_id, document_id, content_item_id),
    FOREIGN KEY (tenant_id, content_item_id, item_version_id)
        REFERENCES document_content_item_versions(tenant_id, content_item_id, item_version_id),
    FOREIGN KEY (tenant_id, supplied_by_participant_id)
        REFERENCES workflow_document_participants(tenant_id, participant_id) ON DELETE SET NULL
);

CREATE TABLE workflow_evidence_processing_jobs (
    evidence_processing_job_id uuid PRIMARY KEY,
    tenant_id text NOT NULL,
    document_id uuid NOT NULL,
    evidence_requirement_id uuid NOT NULL,
    evidence_file_id uuid NOT NULL,
    status text NOT NULL DEFAULT 'Pending' CHECK (status IN (
        'Pending', 'Processing', 'RetryScheduled', 'Completed', 'DeadLettered')),
    attempt_count integer NOT NULL DEFAULT 0 CHECK (attempt_count >= 0),
    available_at timestamptz NOT NULL DEFAULT now(),
    locked_by text NULL,
    locked_at timestamptz NULL,
    completed_at timestamptz NULL,
    last_error_code text NULL,
    created_at timestamptz NOT NULL DEFAULT now(),
    UNIQUE (tenant_id, evidence_file_id),
    FOREIGN KEY (tenant_id, evidence_requirement_id)
        REFERENCES workflow_evidence_requirements(tenant_id, evidence_requirement_id) ON DELETE CASCADE,
    FOREIGN KEY (tenant_id, evidence_file_id)
        REFERENCES workflow_evidence_files(tenant_id, evidence_file_id) ON DELETE CASCADE
);

CREATE INDEX ix_workflow_evidence_processing_due
    ON workflow_evidence_processing_jobs(status, available_at, created_at);

CREATE TABLE workflow_integration_jobs (
    workflow_integration_job_id uuid PRIMARY KEY,
    tenant_id text NOT NULL,
    document_id uuid NOT NULL,
    workflow_instance_id uuid NOT NULL,
    node_id uuid NOT NULL,
    connection_id uuid NOT NULL,
    job_kind text NOT NULL CHECK (job_kind IN ('IntegrationAction', 'WebhookApiCall')),
    operation_key text NOT NULL CHECK (length(btrim(operation_key)) BETWEEN 1 AND 100),
    request_json jsonb NOT NULL DEFAULT '{}'::jsonb,
    response_json jsonb NULL,
    status text NOT NULL DEFAULT 'Pending' CHECK (status IN (
        'Pending', 'Processing', 'AwaitingCallback', 'RetryScheduled',
        'Succeeded', 'DeadLettered', 'NeedsResolution')),
    attempt_count integer NOT NULL DEFAULT 0 CHECK (attempt_count >= 0),
    maximum_attempts integer NOT NULL DEFAULT 5 CHECK (maximum_attempts BETWEEN 1 AND 20),
    available_at timestamptz NOT NULL DEFAULT now(),
    locked_by text NULL,
    locked_at timestamptz NULL,
    last_error_code text NULL,
    last_error_message text NULL,
    callback_capability_hash text NULL CHECK (
        callback_capability_hash IS NULL OR callback_capability_hash ~ '^[0-9a-f]{64}$'),
    callback_expires_at timestamptz NULL,
    completed_at timestamptz NULL,
    created_at timestamptz NOT NULL DEFAULT now(),
    CHECK ((status = 'AwaitingCallback'
            AND callback_capability_hash IS NOT NULL AND callback_expires_at IS NOT NULL)
        OR (status <> 'AwaitingCallback'
            AND callback_capability_hash IS NULL AND callback_expires_at IS NULL)),
    UNIQUE (tenant_id, workflow_instance_id, node_id),
    FOREIGN KEY (tenant_id, document_id)
        REFERENCES documents(tenant_id, document_id) ON DELETE CASCADE,
    FOREIGN KEY (tenant_id, workflow_instance_id)
        REFERENCES workflow_instances(tenant_id, workflow_instance_id) ON DELETE CASCADE
);

CREATE INDEX ix_workflow_integration_jobs_due
    ON workflow_integration_jobs(status, available_at, created_at);

CREATE UNIQUE INDEX ux_workflow_integration_jobs_callback_capability
    ON workflow_integration_jobs(callback_capability_hash)
    WHERE callback_capability_hash IS NOT NULL;

CREATE INDEX ix_workflow_integration_jobs_callback_expiry
    ON workflow_integration_jobs(callback_expires_at)
    WHERE status = 'AwaitingCallback';

CREATE TABLE workflow_generation_jobs (
    workflow_generation_job_id uuid PRIMARY KEY,
    tenant_id text NOT NULL,
    document_id uuid NOT NULL,
    workflow_instance_id uuid NOT NULL,
    node_id uuid NOT NULL,
    template_id uuid NOT NULL,
    output_name text NOT NULL CHECK (length(btrim(output_name)) BETWEEN 1 AND 512),
    destination_json jsonb NOT NULL DEFAULT '{}'::jsonb,
    status text NOT NULL DEFAULT 'Pending' CHECK (status IN (
        'Pending', 'Processing', 'RetryScheduled', 'Succeeded', 'NeedsResolution')),
    attempt_count integer NOT NULL DEFAULT 0 CHECK (attempt_count >= 0),
    maximum_attempts integer NOT NULL DEFAULT 5 CHECK (maximum_attempts BETWEEN 1 AND 20),
    available_at timestamptz NOT NULL DEFAULT now(),
    locked_by text NULL,
    locked_at timestamptz NULL,
    generated_content_item_id uuid NULL,
    last_error_code text NULL,
    completed_at timestamptz NULL,
    created_at timestamptz NOT NULL DEFAULT now(),
    UNIQUE (tenant_id, workflow_instance_id, node_id),
    FOREIGN KEY (tenant_id, document_id)
        REFERENCES documents(tenant_id, document_id) ON DELETE CASCADE,
    FOREIGN KEY (tenant_id, workflow_instance_id)
        REFERENCES workflow_instances(tenant_id, workflow_instance_id) ON DELETE CASCADE
);

CREATE INDEX ix_workflow_generation_jobs_due
    ON workflow_generation_jobs(status, available_at, created_at);

CREATE TABLE workflow_external_requests (
    external_request_id uuid PRIMARY KEY,
    tenant_id text NOT NULL,
    document_id uuid NOT NULL,
    workflow_instance_id uuid NOT NULL,
    node_id uuid NOT NULL,
    participant_id uuid NOT NULL,
    evidence_requirement_id uuid NULL,
    request_kind text NOT NULL CHECK (request_kind IN ('Information', 'Evidence', 'Correction', 'Signature')),
    channel text NOT NULL CHECK (channel IN ('Email', 'Sms')),
    capability_hash text NOT NULL CHECK (capability_hash ~ '^[0-9a-f]{64}$'),
    protected_capability text NOT NULL,
    state text NOT NULL DEFAULT 'Pending' CHECK (state IN (
        'Pending', 'Queued', 'Delivered', 'Viewed', 'PartiallyCompleted', 'Completed',
        'Expired', 'Revoked', 'DeliveryFailed', 'NoResponse', 'NeedsResolution')),
    allowed_action text NOT NULL CHECK (length(btrim(allowed_action)) BETWEEN 1 AND 80),
    request_payload_json jsonb NOT NULL DEFAULT '{}'::jsonb,
    idempotency_key text NOT NULL CHECK (length(btrim(idempotency_key)) BETWEEN 1 AND 200),
    maximum_reminders integer NOT NULL DEFAULT 0 CHECK (maximum_reminders BETWEEN 0 AND 20),
    reminder_count integer NOT NULL DEFAULT 0 CHECK (reminder_count BETWEEN 0 AND 20),
    reminder_interval_seconds integer NULL CHECK (reminder_interval_seconds BETWEEN 60 AND 2592000),
    maximum_correction_rounds integer NOT NULL DEFAULT 0 CHECK (maximum_correction_rounds BETWEEN 0 AND 10),
    correction_round integer NOT NULL DEFAULT 0 CHECK (correction_round BETWEEN 0 AND 10),
    due_at timestamptz NULL,
    expires_at timestamptz NOT NULL,
    next_reminder_at timestamptz NULL,
    delivered_at timestamptz NULL,
    viewed_at timestamptz NULL,
    completed_at timestamptz NULL,
    revoked_at timestamptz NULL,
    revoked_by text NULL,
    row_version bigint NOT NULL DEFAULT 1 CHECK (row_version > 0),
    created_at timestamptz NOT NULL DEFAULT now(),
    updated_at timestamptz NOT NULL DEFAULT now(),
    UNIQUE (tenant_id, external_request_id),
    UNIQUE (tenant_id, capability_hash),
    UNIQUE (tenant_id, idempotency_key),
    UNIQUE (workflow_instance_id, node_id, correction_round),
    FOREIGN KEY (tenant_id, document_id)
        REFERENCES documents(tenant_id, document_id) ON DELETE CASCADE,
    FOREIGN KEY (tenant_id, workflow_instance_id)
        REFERENCES workflow_instances(tenant_id, workflow_instance_id) ON DELETE CASCADE,
    FOREIGN KEY (tenant_id, participant_id)
        REFERENCES workflow_document_participants(tenant_id, participant_id),
    FOREIGN KEY (tenant_id, evidence_requirement_id)
        REFERENCES workflow_evidence_requirements(tenant_id, evidence_requirement_id) ON DELETE SET NULL,
    CHECK (reminder_count <= maximum_reminders),
    CHECK ((maximum_reminders = 0 AND reminder_interval_seconds IS NULL) OR
           (maximum_reminders > 0 AND reminder_interval_seconds IS NOT NULL)),
    CHECK (correction_round <= maximum_correction_rounds)
);

CREATE TABLE workflow_external_request_submissions (
    external_request_submission_id uuid PRIMARY KEY,
    tenant_id text NOT NULL,
    external_request_id uuid NOT NULL,
    idempotency_hash text NOT NULL CHECK (idempotency_hash ~ '^[0-9a-f]{64}$'),
    submitted_at timestamptz NOT NULL DEFAULT now(),
    UNIQUE (tenant_id, external_request_id, idempotency_hash),
    FOREIGN KEY (tenant_id, external_request_id)
        REFERENCES workflow_external_requests(tenant_id, external_request_id) ON DELETE CASCADE
);

CREATE TABLE workflow_communication_deliveries (
    communication_delivery_id uuid PRIMARY KEY,
    tenant_id text NOT NULL,
    document_id uuid NOT NULL,
    workflow_instance_id uuid NOT NULL,
    external_request_id uuid NULL,
    participant_id uuid NOT NULL,
    channel text NOT NULL CHECK (channel IN ('Email', 'Sms')),
    provider_key text NOT NULL,
    template_key text NOT NULL,
    idempotency_key text NOT NULL,
    provider_message_id text NULL,
    state text NOT NULL DEFAULT 'Queued' CHECK (state IN (
        'Queued', 'Sending', 'Delivered', 'Failed', 'DeadLettered', 'Suppressed')),
    attempt_count integer NOT NULL DEFAULT 0 CHECK (attempt_count >= 0),
    last_error_code text NULL,
    available_at timestamptz NOT NULL DEFAULT now(),
    sent_at timestamptz NULL,
    delivered_at timestamptz NULL,
    created_at timestamptz NOT NULL DEFAULT now(),
    updated_at timestamptz NOT NULL DEFAULT now(),
    UNIQUE (tenant_id, communication_delivery_id),
    UNIQUE (tenant_id, idempotency_key),
    FOREIGN KEY (tenant_id, document_id)
        REFERENCES documents(tenant_id, document_id) ON DELETE CASCADE,
    FOREIGN KEY (tenant_id, workflow_instance_id)
        REFERENCES workflow_instances(tenant_id, workflow_instance_id) ON DELETE CASCADE,
    FOREIGN KEY (tenant_id, external_request_id)
        REFERENCES workflow_external_requests(tenant_id, external_request_id) ON DELETE SET NULL,
    FOREIGN KEY (tenant_id, participant_id)
        REFERENCES workflow_document_participants(tenant_id, participant_id)
);

CREATE TABLE workflow_sms_notification_jobs (
    notification_id uuid PRIMARY KEY,
    tenant_id text NOT NULL REFERENCES tenants(tenant_id),
    room_id uuid NULL REFERENCES rooms(room_id),
    requested_by_user_id text NOT NULL,
    idempotency_key text NOT NULL,
    correlation_id text NULL,
    to_phone text NOT NULL CHECK (length(to_phone) BETWEEN 7 AND 32),
    body text NOT NULL CHECK (length(body) BETWEEN 1 AND 1600),
    status text NOT NULL DEFAULT 'Queued' CHECK (status IN (
        'Queued', 'Processing', 'RetryScheduled', 'Succeeded', 'DeadLettered')),
    attempts integer NOT NULL DEFAULT 0 CHECK (attempts >= 0),
    max_attempts integer NOT NULL DEFAULT 5 CHECK (max_attempts BETWEEN 1 AND 20),
    available_at timestamptz NOT NULL DEFAULT now(),
    locked_at timestamptz NULL,
    locked_by text NULL,
    provider_message_id text NULL,
    last_error_code text NULL,
    last_error_message text NULL,
    created_at timestamptz NOT NULL DEFAULT now(),
    sent_at timestamptz NULL,
    UNIQUE (tenant_id, idempotency_key)
);

CREATE TABLE workflow_search_projection_events (
    projection_event_id uuid PRIMARY KEY,
    tenant_id text NOT NULL,
    document_id uuid NOT NULL,
    event_type text NOT NULL,
    source_id uuid NOT NULL,
    source_version bigint NOT NULL CHECK (source_version > 0),
    payload_json jsonb NOT NULL DEFAULT '{}'::jsonb,
    state text NOT NULL DEFAULT 'Pending'
        CHECK (state IN ('Pending', 'Processing', 'Completed', 'Failed', 'DeadLettered')),
    attempt_count integer NOT NULL DEFAULT 0 CHECK (attempt_count >= 0),
    available_at timestamptz NOT NULL DEFAULT now(),
    locked_by text NULL,
    locked_at timestamptz NULL,
    last_error_code text NULL,
    created_at timestamptz NOT NULL DEFAULT now(),
    completed_at timestamptz NULL,
    UNIQUE (tenant_id, event_type, source_id, source_version),
    FOREIGN KEY (tenant_id, document_id)
        REFERENCES documents(tenant_id, document_id) ON DELETE CASCADE
);

-- Keep the unified projection synchronized no matter which existing intake or
-- runtime path starts or advances the workflow. The outbox uniqueness key makes
-- retries and repeated updates for the same row version idempotent.
CREATE OR REPLACE FUNCTION enqueue_workflow_instance_projection_event()
RETURNS trigger
LANGUAGE plpgsql
AS $$
BEGIN
    INSERT INTO workflow_search_projection_events (
        projection_event_id, tenant_id, document_id, event_type, source_id,
        source_version, payload_json)
    VALUES (
        gen_random_uuid(), NEW.tenant_id, NEW.document_id, 'WorkflowInstance',
        NEW.workflow_instance_id, NEW.row_version,
        jsonb_build_object('status', NEW.status, 'currentNodeId', NEW.current_node_id))
    ON CONFLICT (tenant_id, event_type, source_id, source_version) DO NOTHING;
    RETURN NEW;
END;
$$;

DROP TRIGGER IF EXISTS workflow_instances_projection_outbox ON workflow_instances;
CREATE TRIGGER workflow_instances_projection_outbox
AFTER INSERT OR UPDATE OF status, current_node_id, current_node_name,
    current_stage_key, current_stage_name, owner_user_id, due_at, sla_state, row_version
ON workflow_instances
FOR EACH ROW
EXECUTE FUNCTION enqueue_workflow_instance_projection_event();

-- Existing active and completed instances need an initial projection after an
-- upgrade even though no new runtime mutation has occurred yet.
INSERT INTO workflow_search_projection_events (
    projection_event_id, tenant_id, document_id, event_type, source_id,
    source_version, payload_json)
SELECT gen_random_uuid(), tenant_id, document_id, 'WorkflowInstance',
       workflow_instance_id, row_version,
       jsonb_build_object('status', status, 'currentNodeId', current_node_id)
FROM workflow_instances
ON CONFLICT (tenant_id, event_type, source_id, source_version) DO NOTHING;

CREATE INDEX ix_document_workflow_projection_repository
    ON document_workflow_projections(tenant_id, room_id, workflow_status, due_at, document_id);
CREATE INDEX ix_workflow_participants_document
    ON workflow_document_participants(tenant_id, document_id, is_active, role_code);
CREATE INDEX ix_workflow_participants_search
    ON workflow_document_participants(tenant_id, lower(display_name), lower(organization_name))
    WHERE is_active = true;
CREATE INDEX ix_workflow_evidence_document
    ON workflow_evidence_requirements(tenant_id, document_id, state, due_at);
CREATE INDEX ix_workflow_external_requests_due
    ON workflow_external_requests(state, next_reminder_at, due_at, expires_at)
    WHERE state IN ('Pending', 'Queued', 'Delivered', 'Viewed', 'PartiallyCompleted');
CREATE INDEX ix_workflow_communication_delivery_queue
    ON workflow_communication_deliveries(state, available_at)
    WHERE state IN ('Queued', 'Failed');
CREATE INDEX ix_workflow_projection_events_queue
    ON workflow_search_projection_events(state, available_at, created_at)
    WHERE state IN ('Pending', 'Failed');

-- Evidence gates reuse the durable Workflow scheduler so waiting survives restarts
-- and remains safe under concurrent workers.
ALTER TABLE workflow_scheduled_actions
    DROP CONSTRAINT IF EXISTS workflow_scheduled_actions_action_type_check;
ALTER TABLE workflow_scheduled_actions
    ADD CONSTRAINT workflow_scheduled_actions_action_type_check
    CHECK (action_type IN ('Timer', 'Escalation', 'EvidenceGate',
        'EvidenceValidationGate', 'ExternalRequestGate', 'SignatureGate', 'IntegrationGate',
        'GenerationGate'));

DO $$
BEGIN
    IF to_regclass('external_signature_envelopes') IS NOT NULL THEN
        ALTER TABLE external_signature_envelopes
            ADD COLUMN IF NOT EXISTS workflow_node_id uuid NULL;
        CREATE UNIQUE INDEX IF NOT EXISTS ux_external_signature_workflow_node
            ON external_signature_envelopes(tenant_id, workflow_instance_id, workflow_node_id)
            WHERE workflow_instance_id IS NOT NULL AND workflow_node_id IS NOT NULL;
    END IF;
END $$;

ALTER TABLE workflow_document_action_history
    DROP CONSTRAINT IF EXISTS workflow_document_action_history_action_type_check;
ALTER TABLE workflow_document_action_history
    ADD CONSTRAINT workflow_document_action_history_action_type_check
    CHECK (action_type IN ('SetMetadata', 'ChangeDocumentStatus', 'MoveDocument',
        'AssignOwner', 'ResolveParticipant', 'UpdateParticipant',
        'EvidenceRequirement', 'AddSupportingFile'));

COMMENT ON TABLE workflow_document_participants IS
    'Structured participants attached to one governed Document Record; not flattened index fields.';
COMMENT ON TABLE workflow_evidence_requirements IS
    'Structured evidence requirements attached to one governed Document Record; not separate workflows.';
COMMENT ON TABLE workflow_search_projection_events IS
    'Durable idempotent outbox for tenant-scoped unified Document Workflow search projections.';
