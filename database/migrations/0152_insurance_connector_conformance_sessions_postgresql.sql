CREATE TABLE insurance_connector_conformance_sessions (
    session_id uuid PRIMARY KEY,
    tenant_id text NOT NULL REFERENCES tenants(tenant_id) ON DELETE CASCADE,
    adapter_id uuid NOT NULL,
    connection_id uuid NOT NULL,
    adapter_code text NOT NULL,
    adapter_version text NOT NULL,
    customer_system_profile text NOT NULL,
    contract_version text NOT NULL,
    conformance_suite_version text NOT NULL,
    status text NOT NULL DEFAULT 'Pending'
        CHECK (status IN ('Pending', 'Running', 'Succeeded', 'Failed', 'Cancelled', 'NeedsAttention')),
    total_jobs integer NOT NULL CHECK (total_jobs > 0),
    succeeded_jobs integer NOT NULL DEFAULT 0 CHECK (succeeded_jobs >= 0),
    failed_jobs integer NOT NULL DEFAULT 0 CHECK (failed_jobs >= 0),
    attestation_json jsonb NULL CHECK (
        attestation_json IS NULL OR jsonb_typeof(attestation_json) = 'object'),
    failure_code text NULL,
    row_version bigint NOT NULL DEFAULT 1,
    created_by text NOT NULL,
    updated_by text NOT NULL,
    created_at timestamptz NOT NULL DEFAULT now(),
    updated_at timestamptz NOT NULL DEFAULT now(),
    completed_at timestamptz NULL,
    FOREIGN KEY (tenant_id, adapter_id)
        REFERENCES insurance_connector_adapters(tenant_id, adapter_id) ON DELETE CASCADE,
    FOREIGN KEY (tenant_id, connection_id)
        REFERENCES integration_connections(tenant_id, connection_id) ON DELETE CASCADE,
    UNIQUE (tenant_id, session_id),
    CHECK (succeeded_jobs + failed_jobs <= total_jobs),
    CHECK ((status = 'Succeeded') = (attestation_json IS NOT NULL))
);

CREATE TABLE insurance_connector_conformance_jobs (
    job_id uuid PRIMARY KEY,
    tenant_id text NOT NULL REFERENCES tenants(tenant_id) ON DELETE CASCADE,
    session_id uuid NOT NULL,
    operation_code text NOT NULL,
    execution_kind text NOT NULL CHECK (execution_kind IN ('Initial', 'IdempotencyReplay')),
    request_json jsonb NOT NULL CHECK (jsonb_typeof(request_json) = 'object'),
    response_json jsonb NULL CHECK (response_json IS NULL OR jsonb_typeof(response_json) = 'object'),
    status text NOT NULL DEFAULT 'Pending'
        CHECK (status IN ('Pending', 'Processing', 'Succeeded', 'Failed')),
    attempt_count integer NOT NULL DEFAULT 0 CHECK (attempt_count >= 0),
    maximum_attempts integer NOT NULL CHECK (maximum_attempts BETWEEN 1 AND 10),
    available_at timestamptz NOT NULL DEFAULT now(),
    lease_id uuid NULL,
    lease_owner text NULL,
    lease_expires_at timestamptz NULL,
    error_code text NULL,
    updated_by text NOT NULL,
    completed_at timestamptz NULL,
    created_at timestamptz NOT NULL DEFAULT now(),
    updated_at timestamptz NOT NULL DEFAULT now(),
    FOREIGN KEY (tenant_id, session_id)
        REFERENCES insurance_connector_conformance_sessions(tenant_id, session_id) ON DELETE CASCADE,
    UNIQUE (tenant_id, session_id, operation_code, execution_kind),
    CHECK ((status = 'Processing') =
        (lease_id IS NOT NULL AND lease_owner IS NOT NULL AND lease_expires_at IS NOT NULL)),
    CHECK (status <> 'Succeeded' OR response_json IS NOT NULL)
);

CREATE INDEX ix_insurance_conformance_sessions_tenant_status
    ON insurance_connector_conformance_sessions(tenant_id, status, created_at DESC);

CREATE UNIQUE INDEX ux_insurance_conformance_active_session
    ON insurance_connector_conformance_sessions(tenant_id, adapter_id)
    WHERE status IN ('Pending', 'Running');

CREATE INDEX ix_insurance_conformance_jobs_claim
    ON insurance_connector_conformance_jobs(tenant_id, status, available_at, created_at);

COMMENT ON TABLE insurance_connector_conformance_sessions IS
    'Durable tenant-scoped execution of the canonical insurance contract against a customer-approved sandbox.';

COMMENT ON TABLE insurance_connector_conformance_jobs IS
    'Lease-owned synthetic conformance operations claimed by an insurer-specific connector worker; no credentials are returned.';

CREATE TABLE insurance_connector_conformance_events (
    event_id uuid PRIMARY KEY,
    tenant_id text NOT NULL REFERENCES tenants(tenant_id) ON DELETE CASCADE,
    session_id uuid NOT NULL,
    entity_type text NOT NULL CHECK (entity_type IN ('Session', 'Job')),
    entity_id uuid NOT NULL,
    operation_code text NULL,
    previous_status text NULL,
    current_status text NOT NULL,
    attempt integer NULL,
    actor_user_id text NOT NULL,
    occurred_at timestamptz NOT NULL DEFAULT now(),
    FOREIGN KEY (tenant_id, session_id)
        REFERENCES insurance_connector_conformance_sessions(tenant_id, session_id) ON DELETE CASCADE
);

CREATE INDEX ix_insurance_conformance_events_session
    ON insurance_connector_conformance_events(tenant_id, session_id, occurred_at, event_id);

CREATE FUNCTION record_insurance_conformance_session_event() RETURNS trigger
LANGUAGE plpgsql AS $$
BEGIN
    IF TG_OP = 'INSERT' THEN
        INSERT INTO insurance_connector_conformance_events (
            event_id, tenant_id, session_id, entity_type, entity_id,
            previous_status, current_status, actor_user_id)
        VALUES (gen_random_uuid(), NEW.tenant_id, NEW.session_id, 'Session', NEW.session_id,
            NULL, NEW.status, NEW.updated_by);
    ELSIF OLD.status IS DISTINCT FROM NEW.status THEN
        INSERT INTO insurance_connector_conformance_events (
            event_id, tenant_id, session_id, entity_type, entity_id,
            previous_status, current_status, actor_user_id)
        VALUES (gen_random_uuid(), NEW.tenant_id, NEW.session_id, 'Session', NEW.session_id,
            OLD.status, NEW.status, NEW.updated_by);
    END IF;
    RETURN NEW;
END $$;

CREATE FUNCTION record_insurance_conformance_job_event() RETURNS trigger
LANGUAGE plpgsql AS $$
BEGIN
    IF TG_OP = 'INSERT' THEN
        INSERT INTO insurance_connector_conformance_events (
            event_id, tenant_id, session_id, entity_type, entity_id, operation_code,
            previous_status, current_status, attempt, actor_user_id)
        VALUES (gen_random_uuid(), NEW.tenant_id, NEW.session_id, 'Job', NEW.job_id,
            NEW.operation_code, NULL, NEW.status, NEW.attempt_count, NEW.updated_by);
    ELSIF OLD.status IS DISTINCT FROM NEW.status THEN
        INSERT INTO insurance_connector_conformance_events (
            event_id, tenant_id, session_id, entity_type, entity_id, operation_code,
            previous_status, current_status, attempt, actor_user_id)
        VALUES (gen_random_uuid(), NEW.tenant_id, NEW.session_id, 'Job', NEW.job_id,
            NEW.operation_code, OLD.status, NEW.status, NEW.attempt_count, NEW.updated_by);
    END IF;
    RETURN NEW;
END $$;

CREATE TRIGGER trg_insurance_conformance_session_event
AFTER INSERT OR UPDATE OF status ON insurance_connector_conformance_sessions
FOR EACH ROW EXECUTE FUNCTION record_insurance_conformance_session_event();

CREATE TRIGGER trg_insurance_conformance_job_event
AFTER INSERT OR UPDATE OF status ON insurance_connector_conformance_jobs
FOR EACH ROW EXECUTE FUNCTION record_insurance_conformance_job_event();
