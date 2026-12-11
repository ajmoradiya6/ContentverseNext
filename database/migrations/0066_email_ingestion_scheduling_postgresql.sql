ALTER TABLE integration_connections
    ADD COLUMN next_run_at timestamptz NULL,
    ADD COLUMN last_run_at timestamptz NULL,
    ADD COLUMN failure_count integer NOT NULL DEFAULT 0 CHECK (failure_count >= 0),
    ADD COLUMN continuation_cursor text NULL CHECK (continuation_cursor IS NULL OR length(continuation_cursor) <= 8000),
    ADD COLUMN lease_owner text NULL,
    ADD COLUMN lease_expires_at timestamptz NULL,
    ADD COLUMN last_execution_id uuid NULL;

UPDATE integration_connections
SET next_run_at = now()
WHERE status = 'Active' AND provider_code = 'email-ingestion';

CREATE INDEX ix_integration_connections_scheduled_claim
    ON integration_connections(provider_code, next_run_at, lease_expires_at)
    WHERE status = 'Active';

COMMENT ON COLUMN integration_connections.continuation_cursor IS
    'Opaque provider continuation or delta cursor. Never exposed to end users or audit metadata.';
