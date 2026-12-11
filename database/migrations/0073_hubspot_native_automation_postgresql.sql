ALTER TABLE hubspot_document_links
    ADD COLUMN next_status_sync_at timestamptz NULL;

CREATE UNIQUE INDEX ux_integration_connections_hubspot_portal
    ON integration_connections ((settings_json ->> 'portalId'))
    WHERE provider_code = 'hubspot' AND status = 'Active'
      AND settings_json ->> 'portalId' IS NOT NULL;

UPDATE hubspot_document_links
SET next_status_sync_at = now()
WHERE status = 'Published';

CREATE INDEX ix_hubspot_document_links_status_sync
    ON hubspot_document_links(next_status_sync_at, lease_expires_at)
    WHERE status = 'Published' AND next_status_sync_at IS NOT NULL;

CREATE TABLE hubspot_webhook_events (
    webhook_event_id uuid PRIMARY KEY,
    tenant_id text NOT NULL REFERENCES tenants(tenant_id) ON DELETE CASCADE,
    connection_id uuid NOT NULL REFERENCES integration_connections(connection_id) ON DELETE CASCADE,
    external_event_id text NOT NULL CHECK (length(external_event_id) BETWEEN 1 AND 100),
    subscription_type text NOT NULL CHECK (length(subscription_type) BETWEEN 1 AND 120),
    record_type text NOT NULL CHECK (record_type IN ('Deal','Ticket')),
    record_id text NOT NULL CHECK (record_id ~ '^[0-9]{1,30}$'),
    property_name text NULL CHECK (property_name IS NULL OR length(property_name) <= 100),
    property_value text NULL CHECK (property_value IS NULL OR length(property_value) <= 1000),
    occurred_at timestamptz NOT NULL,
    payload_json jsonb NOT NULL,
    status text NOT NULL DEFAULT 'Pending' CHECK (status IN ('Pending','Processing','Completed','Failed','NeedsAttention')),
    attempt integer NOT NULL DEFAULT 0 CHECK (attempt BETWEEN 0 AND 100),
    maximum_attempts integer NOT NULL DEFAULT 5 CHECK (maximum_attempts BETWEEN 1 AND 100),
    next_attempt_at timestamptz NOT NULL DEFAULT now(),
    lease_owner text NULL CHECK (lease_owner IS NULL OR length(lease_owner) <= 200),
    lease_expires_at timestamptz NULL,
    error_code text NULL CHECK (error_code IS NULL OR length(error_code) <= 120),
    error_message text NULL CHECK (error_message IS NULL OR length(error_message) <= 4000),
    created_at timestamptz NOT NULL DEFAULT now(),
    updated_at timestamptz NOT NULL DEFAULT now(),
    completed_at timestamptz NULL,
    UNIQUE (connection_id, external_event_id)
);

CREATE INDEX ix_hubspot_webhook_events_due
    ON hubspot_webhook_events(next_attempt_at, lease_expires_at)
    WHERE status IN ('Pending','Failed');

COMMENT ON TABLE hubspot_webhook_events IS
    'Signed, replay-safe HubSpot Deal and Ticket events used to trigger assigned Contentverse workflows.';
