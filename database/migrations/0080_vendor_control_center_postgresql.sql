CREATE TABLE vendor_administration_audit (
    vendor_audit_id uuid PRIMARY KEY,
    vendor_subject text NOT NULL CHECK (length(btrim(vendor_subject)) BETWEEN 1 AND 500),
    vendor_display_name text NOT NULL CHECK (length(btrim(vendor_display_name)) BETWEEN 1 AND 500),
    action text NOT NULL CHECK (length(btrim(action)) BETWEEN 1 AND 120),
    tenant_id text NULL REFERENCES tenants(tenant_id),
    correlation_id text NULL CHECK (correlation_id IS NULL OR length(correlation_id) <= 200),
    occurred_at timestamptz NOT NULL
);

CREATE INDEX ix_vendor_administration_audit_occurred
    ON vendor_administration_audit(occurred_at DESC);

CREATE INDEX ix_vendor_administration_audit_tenant
    ON vendor_administration_audit(tenant_id, occurred_at DESC)
    WHERE tenant_id IS NOT NULL;

CREATE INDEX ix_audit_events_tenant_user_activity
    ON audit_events(tenant_id, occurred_at DESC, user_id)
    WHERE succeeded;

CREATE INDEX ix_documents_vendor_usage
    ON documents(tenant_id, status, updated_at DESC);

COMMENT ON TABLE vendor_administration_audit IS
    'Immutable access history for vendor control-center reads and future controlled operations. It contains no customer content.';

