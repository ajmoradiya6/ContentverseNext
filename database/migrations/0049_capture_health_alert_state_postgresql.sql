CREATE TABLE capture_health_alert_state (
    tenant_id text PRIMARY KEY REFERENCES tenants(tenant_id) ON DELETE CASCADE,
    is_active boolean NOT NULL DEFAULT false,
    fingerprint text NULL,
    generation bigint NOT NULL DEFAULT 0 CHECK (generation >= 0),
    activated_at timestamptz NULL,
    last_evaluated_at timestamptz NOT NULL,
    last_notification_at timestamptz NULL,
    resolved_at timestamptz NULL,
    updated_at timestamptz NOT NULL DEFAULT now(),
    CHECK (NOT is_active OR fingerprint IS NOT NULL)
);

CREATE INDEX ix_capture_health_alert_active
    ON capture_health_alert_state (is_active, last_notification_at)
    WHERE is_active;

COMMENT ON TABLE capture_health_alert_state IS
    'Tenant-scoped deduplication and recovery state for capture operations health alerts.';
