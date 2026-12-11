CREATE TABLE vendor_customer_risk_snapshots (
    snapshot_day date NOT NULL,
    tenant_id text NOT NULL REFERENCES tenants(tenant_id) ON DELETE CASCADE,
    risk_score integer NOT NULL CHECK (risk_score BETWEEN 0 AND 100),
    risk_level text NOT NULL CHECK (risk_level IN ('Healthy', 'Attention', 'Critical')),
    captured_at timestamptz NOT NULL,
    PRIMARY KEY (snapshot_day, tenant_id)
);

CREATE INDEX ix_vendor_customer_risk_snapshots_tenant_day
    ON vendor_customer_risk_snapshots(tenant_id, snapshot_day DESC);

COMMENT ON TABLE vendor_customer_risk_snapshots IS
    'Daily aggregate customer-success risk scores. Contains no document names, metadata values, OCR, or customer content.';
