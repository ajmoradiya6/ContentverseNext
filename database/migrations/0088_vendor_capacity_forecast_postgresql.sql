CREATE TABLE vendor_capacity_snapshots (
    snapshot_day date NOT NULL,
    tenant_id text NOT NULL REFERENCES tenants(tenant_id) ON DELETE CASCADE,
    purchased_seats integer NOT NULL CHECK (purchased_seats >= 0),
    assigned_seats integer NOT NULL CHECK (assigned_seats >= 0),
    document_count bigint NOT NULL CHECK (document_count >= 0),
    storage_bytes bigint NOT NULL CHECK (storage_bytes >= 0),
    captured_at timestamptz NOT NULL,
    PRIMARY KEY (snapshot_day, tenant_id)
);

CREATE INDEX ix_vendor_capacity_snapshots_tenant_day
    ON vendor_capacity_snapshots(tenant_id, snapshot_day DESC);

COMMENT ON TABLE vendor_capacity_snapshots IS
    'Daily aggregate SaaS capacity history for explainable seat, document, and storage forecasting; contains no customer content.';
