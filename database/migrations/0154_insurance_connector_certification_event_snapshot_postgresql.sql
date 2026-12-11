ALTER TABLE insurance_connector_certification_events
    ADD COLUMN connection_id uuid NULL,
    ADD COLUMN adapter_code text NULL,
    ADD COLUMN customer_system_profile text NULL,
    ADD COLUMN certification_expires_at timestamptz NULL;

UPDATE insurance_connector_certification_events event
SET connection_id = adapter.connection_id,
    adapter_code = adapter.adapter_code,
    customer_system_profile = adapter.customer_system_profile
FROM insurance_connector_adapters adapter
WHERE adapter.tenant_id = event.tenant_id
  AND adapter.adapter_id = event.adapter_id;

ALTER TABLE insurance_connector_certification_events
    ALTER COLUMN connection_id SET NOT NULL,
    ALTER COLUMN adapter_code SET NOT NULL,
    ALTER COLUMN customer_system_profile SET NOT NULL,
    ADD CONSTRAINT fk_insurance_connector_certification_event_connection
        FOREIGN KEY (tenant_id, connection_id)
        REFERENCES integration_connections(tenant_id, connection_id);

COMMENT ON COLUMN insurance_connector_certification_events.connection_id IS
    'Point-in-time tenant integration connection identity captured with the lifecycle event.';

COMMENT ON COLUMN insurance_connector_certification_events.adapter_code IS
    'Point-in-time canonical adapter code captured with the lifecycle event.';

COMMENT ON COLUMN insurance_connector_certification_events.customer_system_profile IS
    'Point-in-time insurer system profile captured with the lifecycle event.';

COMMENT ON COLUMN insurance_connector_certification_events.certification_expires_at IS
    'Point-in-time certification expiry captured with certification and later lifecycle events.';
