CREATE TABLE vendor_revenue_snapshots (
    snapshot_day date NOT NULL,
    currency text NOT NULL CHECK (length(currency) = 3),
    tenant_id text NOT NULL REFERENCES tenants(tenant_id) ON DELETE CASCADE,
    projected_mrr_minor bigint NOT NULL CHECK (projected_mrr_minor >= 0),
    revenue_at_risk_mrr_minor bigint NOT NULL CHECK (revenue_at_risk_mrr_minor >= 0),
    subscription_status text NOT NULL,
    captured_at timestamptz NOT NULL,
    PRIMARY KEY (snapshot_day, currency, tenant_id)
);

CREATE INDEX ix_vendor_revenue_snapshots_currency_day
    ON vendor_revenue_snapshots(currency, snapshot_day DESC);

COMMENT ON TABLE vendor_revenue_snapshots IS
    'Daily vendor recurring-revenue projections based on mapped prices and seat quantities; contains no customer content or payment credentials.';
