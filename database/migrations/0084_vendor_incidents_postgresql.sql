CREATE TABLE vendor_health_observations (
    observation_id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    source_type text NOT NULL CHECK (source_type IN ('Service', 'Dependency', 'Queue')),
    source_key text NOT NULL CHECK (length(btrim(source_key)) BETWEEN 1 AND 120),
    display_name text NOT NULL CHECK (length(btrim(display_name)) BETWEEN 1 AND 240),
    status text NOT NULL CHECK (status IN ('Healthy', 'Degraded', 'Down', 'Unknown', 'Stopped')),
    detail text NOT NULL DEFAULT '',
    observed_at timestamptz NOT NULL
);

CREATE INDEX ix_vendor_health_observations_source_time
    ON vendor_health_observations(source_type, source_key, observed_at DESC);

CREATE INDEX ix_vendor_health_observations_time
    ON vendor_health_observations(observed_at DESC);

CREATE TABLE vendor_incidents (
    incident_id uuid PRIMARY KEY,
    fingerprint text NOT NULL CHECK (length(btrim(fingerprint)) BETWEEN 3 AND 260),
    source_type text NOT NULL CHECK (source_type IN ('Service', 'Dependency', 'Queue')),
    source_key text NOT NULL CHECK (length(btrim(source_key)) BETWEEN 1 AND 120),
    display_name text NOT NULL CHECK (length(btrim(display_name)) BETWEEN 1 AND 240),
    title text NOT NULL CHECK (length(btrim(title)) BETWEEN 1 AND 500),
    detail text NOT NULL DEFAULT '',
    severity text NOT NULL CHECK (severity IN ('Information', 'Warning', 'High', 'Critical')),
    status text NOT NULL CHECK (status IN ('Open', 'Resolved')),
    affected_customer_count integer NOT NULL DEFAULT 0 CHECK (affected_customer_count >= 0),
    affected_customers_json jsonb NOT NULL DEFAULT '[]'::jsonb CHECK (jsonb_typeof(affected_customers_json) = 'array'),
    opened_at timestamptz NOT NULL,
    last_observed_at timestamptz NOT NULL,
    healthy_since timestamptz NULL,
    resolved_at timestamptz NULL,
    notification_generation integer NOT NULL DEFAULT 1 CHECK (notification_generation > 0),
    CHECK ((status = 'Open' AND resolved_at IS NULL) OR (status = 'Resolved' AND resolved_at IS NOT NULL))
);

CREATE UNIQUE INDEX ux_vendor_incidents_open_fingerprint
    ON vendor_incidents(fingerprint) WHERE status = 'Open';

CREATE INDEX ix_vendor_incidents_status_opened
    ON vendor_incidents(status, opened_at DESC);

CREATE INDEX ix_vendor_incidents_severity_opened
    ON vendor_incidents(severity, opened_at DESC);

CREATE TABLE vendor_incident_events (
    event_id uuid PRIMARY KEY,
    incident_id uuid NOT NULL REFERENCES vendor_incidents(incident_id) ON DELETE CASCADE,
    kind text NOT NULL CHECK (kind IN ('Opened', 'SeverityChanged', 'RecoveryObserved', 'AutoResolved')),
    severity text NOT NULL CHECK (severity IN ('Information', 'Warning', 'High', 'Critical')),
    detail text NOT NULL DEFAULT '',
    occurred_at timestamptz NOT NULL
);

CREATE INDEX ix_vendor_incident_events_incident_time
    ON vendor_incident_events(incident_id, occurred_at);

CREATE TABLE vendor_maintenance_windows (
    maintenance_window_id uuid PRIMARY KEY,
    name text NOT NULL CHECK (length(btrim(name)) BETWEEN 1 AND 240),
    reason text NOT NULL CHECK (length(btrim(reason)) BETWEEN 1 AND 1000),
    source_type text NULL CHECK (source_type IS NULL OR source_type IN ('Service', 'Dependency', 'Queue')),
    source_key text NULL CHECK (source_key IS NULL OR length(btrim(source_key)) BETWEEN 1 AND 120),
    starts_at timestamptz NOT NULL,
    ends_at timestamptz NOT NULL,
    created_by text NOT NULL CHECK (length(btrim(created_by)) BETWEEN 1 AND 500),
    created_at timestamptz NOT NULL,
    cancelled_at timestamptz NULL,
    cancelled_by text NULL,
    CHECK (ends_at > starts_at),
    CHECK ((source_type IS NULL AND source_key IS NULL) OR source_type IS NOT NULL)
);

CREATE INDEX ix_vendor_maintenance_windows_schedule
    ON vendor_maintenance_windows(starts_at, ends_at)
    WHERE cancelled_at IS NULL;

COMMENT ON TABLE vendor_incidents IS
    'Automatically managed vendor operations incidents. Customer content, filenames, and metadata values are never stored.';

COMMENT ON TABLE vendor_health_observations IS
    'Bounded operational samples used for uptime reporting; contains no customer content.';
