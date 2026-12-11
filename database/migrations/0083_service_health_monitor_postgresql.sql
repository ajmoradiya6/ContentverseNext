CREATE TABLE service_instance_heartbeats (
    service_key text NOT NULL CHECK (length(btrim(service_key)) BETWEEN 1 AND 120),
    instance_id text NOT NULL CHECK (length(btrim(instance_id)) BETWEEN 1 AND 240),
    display_name text NOT NULL CHECK (length(btrim(display_name)) BETWEEN 1 AND 200),
    category text NOT NULL CHECK (category IN ('Core', 'Processing', 'Business', 'Capture')),
    version text NOT NULL CHECK (length(btrim(version)) BETWEEN 1 AND 80),
    environment text NOT NULL CHECK (length(btrim(environment)) BETWEEN 1 AND 120),
    machine_name text NOT NULL CHECK (length(btrim(machine_name)) BETWEEN 1 AND 240),
    status text NOT NULL CHECK (status IN ('Healthy', 'Stopped')),
    started_at timestamptz NOT NULL,
    last_heartbeat_at timestamptz NOT NULL,
    PRIMARY KEY (service_key, instance_id),
    CHECK (last_heartbeat_at >= started_at)
);

CREATE INDEX ix_service_instance_heartbeats_recent
    ON service_instance_heartbeats(service_key, last_heartbeat_at DESC);

COMMENT ON TABLE service_instance_heartbeats IS
    'Operational liveness only: service identity, version, environment, machine, and heartbeat time. No tenant or customer content.';
