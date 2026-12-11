CREATE TABLE vendor_alert_rules (
 rule_id uuid PRIMARY KEY, name text NOT NULL, condition_type text NOT NULL, threshold numeric NULL,
 scope_type text NOT NULL CHECK(scope_type IN('Estate','Plan','Customer')), scope_value text NULL,
 channel text NOT NULL CHECK(channel IN('InApp','Email','InAppAndEmail')),
 frequency text NOT NULL CHECK(frequency IN('Immediate','Daily','Weekly')),
 cooldown_minutes integer NOT NULL CHECK(cooldown_minutes BETWEEN 1 AND 10080), enabled boolean NOT NULL,
 version integer NOT NULL DEFAULT 1, created_by text NOT NULL, updated_by text NOT NULL,
 created_at timestamptz NOT NULL, updated_at timestamptz NOT NULL,
 CHECK((scope_type='Estate' AND scope_value IS NULL) OR (scope_type<>'Estate' AND length(btrim(scope_value))>0))
);
CREATE TABLE vendor_alerts (
 alert_id uuid PRIMARY KEY, rule_id uuid NOT NULL REFERENCES vendor_alert_rules(rule_id) ON DELETE CASCADE,
 fingerprint text NOT NULL, tenant_id text NULL REFERENCES tenants(tenant_id) ON DELETE CASCADE,
 title text NOT NULL, detail text NOT NULL, severity text NOT NULL,
 status text NOT NULL CHECK(status IN('Active','Recovered')), generation integer NOT NULL DEFAULT 1,
 triggered_at timestamptz NOT NULL, last_observed_at timestamptz NOT NULL, recovered_at timestamptz NULL,
 last_notified_at timestamptz NULL, UNIQUE(rule_id,fingerprint)
);
CREATE INDEX ix_vendor_alerts_status_time ON vendor_alerts(status,last_observed_at DESC);
CREATE TABLE vendor_alert_deliveries (
 delivery_id uuid PRIMARY KEY, alert_id uuid NOT NULL REFERENCES vendor_alerts(alert_id) ON DELETE CASCADE,
 rule_id uuid NOT NULL REFERENCES vendor_alert_rules(rule_id) ON DELETE CASCADE,
 channel text NOT NULL CHECK(channel IN('InApp','Email')), status text NOT NULL,
 notification_id uuid NULL, error_code text NULL, created_at timestamptz NOT NULL, completed_at timestamptz NULL
);
CREATE INDEX ix_vendor_alert_deliveries_created ON vendor_alert_deliveries(created_at DESC);
COMMENT ON TABLE vendor_alerts IS 'Automatically managed vendor alerts containing aggregate operational and commercial signals only; no customer content.';
