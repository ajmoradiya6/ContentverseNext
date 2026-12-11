ALTER TABLE insurance_connector_conformance_sessions
    ADD COLUMN connection_version bigint NULL;

UPDATE insurance_connector_conformance_sessions session
SET connection_version = connection.row_version
FROM integration_connections connection
WHERE connection.tenant_id = session.tenant_id
  AND connection.connection_id = session.connection_id;

ALTER TABLE insurance_connector_conformance_sessions
    ALTER COLUMN connection_version SET NOT NULL,
    ADD CONSTRAINT ck_insurance_conformance_connection_version
        CHECK (connection_version > 0);

ALTER TABLE insurance_connector_adapters
    ADD COLUMN certified_connection_version bigint NULL,
    ADD CONSTRAINT ck_insurance_adapter_certified_connection_version
        CHECK (certified_connection_version IS NULL OR certified_connection_version > 0);

-- Legacy certificates predate the signed connection-version claim. Binding them to the current
-- authoritative version preserves upgrade compatibility; every subsequent connection save changes
-- row_version and immediately makes the certificate unusable until a new sandbox run is certified.
UPDATE insurance_connector_adapters adapter
SET certified_connection_version = connection.row_version
FROM integration_connections connection
WHERE connection.tenant_id = adapter.tenant_id
  AND connection.connection_id = adapter.connection_id
  AND adapter.status IN ('Certified', 'Active', 'Suspended', 'Expired')
  AND adapter.evidence_signature IS NOT NULL;

ALTER TABLE insurance_connector_certification_events
    ADD COLUMN certified_connection_version bigint NULL,
    ADD CONSTRAINT ck_insurance_certification_event_connection_version
        CHECK (certified_connection_version IS NULL OR certified_connection_version > 0);

COMMENT ON COLUMN insurance_connector_conformance_sessions.connection_version IS
    'Exact integration connection configuration row version exercised by this customer-sandbox session.';

COMMENT ON COLUMN insurance_connector_adapters.certified_connection_version IS
    'Exact integration connection configuration row version covered by the current signed certification.';

COMMENT ON COLUMN insurance_connector_certification_events.certified_connection_version IS
    'Point-in-time tested integration connection configuration version; null identifies legacy events.';
