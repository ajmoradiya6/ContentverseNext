ALTER TABLE secret_references ADD CONSTRAINT uq_secret_reference_tenant UNIQUE (tenant_id, secret_reference);

CREATE TABLE encrypted_secret_values (
    tenant_id text NOT NULL,
    secret_reference text NOT NULL,
    protected_value text NOT NULL,
    version bigint NOT NULL DEFAULT 1 CHECK (version > 0),
    refresh_operation uuid NULL,
    refresh_started_at timestamptz NULL,
    updated_at timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (tenant_id, secret_reference),
    FOREIGN KEY (tenant_id, secret_reference) REFERENCES secret_references(tenant_id, secret_reference),
    CHECK ((refresh_operation IS NULL) = (refresh_started_at IS NULL))
);

CREATE TABLE credential_rotation_history (
    event_id uuid PRIMARY KEY,
    tenant_id text NOT NULL,
    secret_reference text NOT NULL,
    operation_id uuid NOT NULL,
    event_type text NOT NULL CHECK (event_type IN ('Started', 'Persisted')),
    occurred_at timestamptz NOT NULL DEFAULT now(),
    FOREIGN KEY (tenant_id, secret_reference) REFERENCES secret_references(tenant_id, secret_reference),
    UNIQUE (tenant_id, secret_reference, operation_id, event_type)
);
