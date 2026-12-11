ALTER TABLE insurance_connector_adapters
    ADD COLUMN connector_subject text NULL;

ALTER TABLE insurance_connector_adapters
    ADD CONSTRAINT ck_insurance_connector_adapter_subject
    CHECK (connector_subject IS NULL OR
        (length(btrim(connector_subject)) BETWEEN 1 AND 200
         AND connector_subject = btrim(connector_subject)));

ALTER TABLE insurance_connector_conformance_sessions
    ADD COLUMN connector_subject text;

UPDATE insurance_connector_conformance_sessions
SET connector_subject = 'migration:unbound'
WHERE connector_subject IS NULL;

UPDATE insurance_connector_conformance_sessions
SET status = 'NeedsAttention',
    failure_code = 'ConformanceConnectorIdentityUnbound',
    row_version = row_version + 1,
    updated_by = 'system:connector-identity-migration',
    updated_at = now()
WHERE status IN ('Pending', 'Running');

ALTER TABLE insurance_connector_conformance_sessions
    ALTER COLUMN connector_subject SET NOT NULL,
    ADD CONSTRAINT ck_insurance_connector_session_subject
    CHECK (length(btrim(connector_subject)) BETWEEN 1 AND 200
        AND connector_subject = btrim(connector_subject));

CREATE INDEX ix_insurance_conformance_jobs_connector_claim
    ON insurance_connector_conformance_sessions(tenant_id, connector_subject, status);

COMMENT ON COLUMN insurance_connector_adapters.connector_subject IS
    'Canonical OAuth subject of the dedicated non-human identity allowed to execute sandbox conformance jobs.';

COMMENT ON COLUMN insurance_connector_conformance_sessions.connector_subject IS
    'Immutable connector identity snapshot authorized to claim and complete this session jobs.';
