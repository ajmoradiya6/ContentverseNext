ALTER TABLE cloud_import_watches
    ADD COLUMN failure_count integer NOT NULL DEFAULT 0 CHECK (failure_count >= 0),
    ADD COLUMN last_succeeded_at timestamptz NULL,
    ADD COLUMN continuation_cursor text NULL CHECK (continuation_cursor IS NULL OR length(continuation_cursor) <= 4000),
    ADD COLUMN lease_owner text NULL,
    ADD COLUMN lease_expires_at timestamptz NULL,
    ADD COLUMN last_execution_id uuid NULL;

ALTER TABLE cloud_import_connectors
    ADD COLUMN last_tested_at timestamptz NULL,
    ADD COLUMN last_succeeded_at timestamptz NULL,
    ADD COLUMN last_error text NULL CHECK (last_error IS NULL OR length(last_error) <= 4000);

CREATE TABLE integration_executions (
    execution_id uuid PRIMARY KEY,
    tenant_id text NOT NULL REFERENCES tenants(tenant_id) ON DELETE CASCADE,
    provider_code text NOT NULL CHECK (length(btrim(provider_code)) BETWEEN 1 AND 80),
    source_type text NOT NULL CHECK (length(btrim(source_type)) BETWEEN 1 AND 80),
    source_id uuid NOT NULL,
    trigger text NOT NULL CHECK (trigger IN ('Schedule', 'Manual', 'Webhook', 'Retry')),
    status text NOT NULL CHECK (status IN ('Processing', 'Succeeded', 'PartiallySucceeded', 'RetryScheduled', 'DeadLettered')),
    attempt integer NOT NULL CHECK (attempt BETWEEN 1 AND 100),
    maximum_attempts integer NOT NULL CHECK (maximum_attempts BETWEEN 1 AND 100),
    discovered_count integer NOT NULL DEFAULT 0 CHECK (discovered_count >= 0),
    succeeded_count integer NOT NULL DEFAULT 0 CHECK (succeeded_count >= 0),
    skipped_count integer NOT NULL DEFAULT 0 CHECK (skipped_count >= 0),
    failed_count integer NOT NULL DEFAULT 0 CHECK (failed_count >= 0),
    continuation_cursor text NULL CHECK (continuation_cursor IS NULL OR length(continuation_cursor) <= 4000),
    error_code text NULL CHECK (error_code IS NULL OR length(error_code) <= 120),
    error_message text NULL CHECK (error_message IS NULL OR length(error_message) <= 4000),
    worker_id text NOT NULL CHECK (length(btrim(worker_id)) BETWEEN 1 AND 200),
    started_at timestamptz NOT NULL,
    completed_at timestamptz NULL,
    next_retry_at timestamptz NULL,
    created_at timestamptz NOT NULL DEFAULT now()
);

CREATE TABLE integration_execution_items (
    item_id uuid PRIMARY KEY,
    execution_id uuid NOT NULL REFERENCES integration_executions(execution_id) ON DELETE CASCADE,
    tenant_id text NOT NULL REFERENCES tenants(tenant_id) ON DELETE CASCADE,
    provider_code text NOT NULL,
    source_id uuid NOT NULL,
    source_key text NOT NULL CHECK (length(source_key) BETWEEN 1 AND 1000),
    source_fingerprint text NOT NULL CHECK (source_fingerprint ~ '^[0-9a-f]{64}$'),
    status text NOT NULL CHECK (status IN ('Processing', 'Succeeded', 'Skipped', 'Failed')),
    capture_session_id uuid NULL,
    error_code text NULL CHECK (error_code IS NULL OR length(error_code) <= 120),
    error_message text NULL CHECK (error_message IS NULL OR length(error_message) <= 4000),
    started_at timestamptz NOT NULL,
    completed_at timestamptz NULL,
    UNIQUE (execution_id, source_fingerprint),
    FOREIGN KEY (tenant_id, capture_session_id) REFERENCES capture_sessions(tenant_id, session_id)
);

CREATE INDEX ix_integration_executions_tenant_started
    ON integration_executions(tenant_id, started_at DESC);
CREATE INDEX ix_integration_executions_health
    ON integration_executions(tenant_id, status, started_at DESC);
CREATE INDEX ix_integration_execution_items_success
    ON integration_execution_items(tenant_id, provider_code, source_id, source_fingerprint)
    WHERE status IN ('Succeeded', 'Skipped');
CREATE INDEX ix_cloud_import_watches_lease
    ON cloud_import_watches(next_run_at, lease_expires_at) WHERE is_enabled;

COMMENT ON TABLE integration_executions IS
    'Provider-neutral durable execution ledger for scheduled, manual, webhook, and retry delivery.';
COMMENT ON TABLE integration_execution_items IS
    'Item-level idempotency, Capture handoff, and failure history shared by all integration providers.';
